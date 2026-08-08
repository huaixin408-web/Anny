using System.Collections.Concurrent;
using System.Text.Json;
using TestTracking.Domain;

namespace TestTracking.Tfs;

public sealed record TfsSyncConfiguration
{
    public TfsSyncConfiguration(
        Guid configVersion,
        IReadOnlyCollection<TfsScope> scopes,
        IReadOnlyCollection<TfsTestPlanSelection> testPlans,
        IReadOnlySet<string>? mappedCompletedStates = null)
    {
        if (configVersion == Guid.Empty)
        {
            throw new ArgumentException("ConfigVersion cannot be empty.", nameof(configVersion));
        }

        ArgumentNullException.ThrowIfNull(scopes);
        ArgumentNullException.ThrowIfNull(testPlans);
        ConfigVersion = configVersion;
        Scopes = scopes;
        TestPlans = testPlans;
        MappedCompletedStates = mappedCompletedStates ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    public TfsSyncConfiguration(
        Guid configVersion,
        IReadOnlyCollection<TfsScope> scopes,
        IReadOnlyCollection<TfsTestPlanSelection> testPlans,
        IReadOnlyDictionary<string, WorkStatus> stateMappings)
        : this(
            configVersion,
            scopes,
            testPlans,
            stateMappings.Where(value => value.Value == WorkStatus.Completed).Select(value => value.Key).ToHashSet(StringComparer.OrdinalIgnoreCase))
    {
    }

    public Guid ConfigVersion { get; }
    public IReadOnlyCollection<TfsScope> Scopes { get; }
    public IReadOnlyCollection<TfsTestPlanSelection> TestPlans { get; }
    public IReadOnlySet<string> MappedCompletedStates { get; }
}

public enum SyncExecutionStatus
{
    Running,
    Succeeded,
    Failed,
    Skipped,
    Cancelled,
}

public sealed record SyncRunRecord(
    Guid RunId,
    Guid ConfigVersion,
    DateTimeOffset AttemptedAt,
    DateTimeOffset? CompletedAt,
    SyncExecutionStatus Status,
    string? SanitizedError,
    IReadOnlyDictionary<string, int> Counts);

public sealed record SyncStagingData(
    Guid SnapshotId,
    Guid RunId,
    Guid ConfigVersion,
    IReadOnlyList<TfsStory> Stories,
    IReadOnlyList<StoryTestCaseLink> Links,
    IReadOnlyList<TfsTestResult> Results,
    IReadOnlyDictionary<TfsStableKey, TestCaseSummary> Aggregates,
    IReadOnlySet<int>? ConfiguredTestPlanIds = null)
{
    public IReadOnlySet<int> ConfiguredPlans => ConfiguredTestPlanIds ?? new HashSet<int>();
}

public sealed record SyncSnapshot(
    Guid SnapshotId,
    Guid RunId,
    Guid ConfigVersion,
    DateTimeOffset PublishedAt,
    IReadOnlyList<TfsStory> Stories,
    IReadOnlyList<StoryTestCaseLink> Links,
    IReadOnlyList<TfsTestResult> Results,
    IReadOnlyDictionary<TfsStableKey, TestCaseSummary> Aggregates,
    IReadOnlySet<int>? ConfiguredTestPlanIds = null)
{
    public IReadOnlySet<int> ConfiguredPlans => ConfiguredTestPlanIds ?? new HashSet<int>();
}

public sealed record SyncRunResult(
    Guid RunId,
    SyncExecutionStatus Status,
    Guid ConfigVersion,
    Guid? SnapshotId,
    string? SanitizedError,
    IReadOnlyDictionary<string, int> Counts)
{
    public bool IsPublished => Status == SyncExecutionStatus.Succeeded && SnapshotId is not null;
}

public sealed class SyncStageException : Exception
{
    public SyncStageException(string stage) : base(stage)
    {
        Stage = stage;
    }

    public string Stage { get; }
}

public interface ISyncSnapshotStore
{
    Task StartRunAsync(SyncRunRecord run, CancellationToken cancellationToken = default);
    Task CompleteRunAsync(SyncRunRecord run, CancellationToken cancellationToken = default);
    Task StageAsync(SyncStagingData staging, CancellationToken cancellationToken = default);
    Task PublishAsync(Guid runId, Guid snapshotId, CancellationToken cancellationToken = default);
    async Task PublishAndCompleteAsync(
        Guid runId,
        Guid snapshotId,
        SyncRunRecord completedRun,
        CancellationToken cancellationToken = default)
    {
        await PublishAsync(runId, snapshotId, cancellationToken).ConfigureAwait(false);
        await CompleteRunAsync(completedRun, cancellationToken).ConfigureAwait(false);
    }
    Task<SyncSnapshot?> GetCurrentAsync(CancellationToken cancellationToken = default);
    Task<SyncSnapshot?> GetPreviousAsync(CancellationToken cancellationToken = default);
    Task CleanupAsync(DateTimeOffset now, CancellationToken cancellationToken = default);
}

public interface ISyncLease : IAsyncDisposable
{
    bool Acquired { get; }
}

public interface ISyncLeaseProvider
{
    Task<ISyncLease> AcquireAsync(Guid configurationId, CancellationToken cancellationToken = default);
}

public sealed class InMemorySyncLeaseProvider : ISyncLeaseProvider
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Locks = new();

    public async Task<ISyncLease> AcquireAsync(Guid configurationId, CancellationToken cancellationToken = default)
    {
        var gate = Locks.GetOrAdd(configurationId, static _ => new SemaphoreSlim(1, 1));
        var acquired = await gate.WaitAsync(0, cancellationToken).ConfigureAwait(false);
        return new Lease(gate, acquired);
    }

    private sealed class Lease(SemaphoreSlim gate, bool acquired) : ISyncLease
    {
        private int _released;
        public bool Acquired => acquired;

        public ValueTask DisposeAsync()
        {
            if (acquired && Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}

public sealed class InMemorySyncSnapshotStore : ISyncSnapshotStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, SyncRunRecord> _runs = [];
    private readonly Dictionary<Guid, SyncStagingData> _staging = [];
    private readonly Dictionary<Guid, SyncSnapshot> _snapshots = [];
    private SyncSnapshot? _current;
    private SyncSnapshot? _previous;

    public IReadOnlyList<SyncRunRecord> Runs
    {
        get { lock (_gate) return _runs.Values.OrderBy(value => value.AttemptedAt).ToArray(); }
    }

    public IReadOnlyList<SyncStagingData> Staging
    {
        get { lock (_gate) return _staging.Values.ToArray(); }
    }

    /// <summary>
    /// Returns the snapshots retained by the in-memory store.  A published
    /// store has the same retention contract as the SQL implementation: only
    /// the current and immediately previous snapshots are addressable.
    /// </summary>
    public IReadOnlyList<SyncSnapshot> PublishedSnapshots
    {
        get
        {
            lock (_gate)
            {
                return _snapshots.Values.OrderBy(value => value.PublishedAt).ToArray();
            }
        }
    }

    private void RetainCurrentAndPrevious()
    {
        var retainedIds = new HashSet<Guid>();
        if (_current is not null)
        {
            retainedIds.Add(_current.SnapshotId);
        }

        if (_previous is not null)
        {
            retainedIds.Add(_previous.SnapshotId);
        }

        foreach (var staleId in _snapshots.Keys.Where(id => !retainedIds.Contains(id)).ToArray())
        {
            _snapshots.Remove(staleId);
        }
    }

    public Task StartRunAsync(SyncRunRecord run, CancellationToken cancellationToken = default)
    {
        lock (_gate) _runs[run.RunId] = run;
        return Task.CompletedTask;
    }

    public Task CompleteRunAsync(SyncRunRecord run, CancellationToken cancellationToken = default)
    {
        lock (_gate) _runs[run.RunId] = run;
        return Task.CompletedTask;
    }

    public Task StageAsync(SyncStagingData staging, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(staging);
        lock (_gate)
        {
            if (!_runs.TryGetValue(staging.RunId, out var run) ||
                run.Status != SyncExecutionStatus.Running ||
                run.ConfigVersion != staging.ConfigVersion)
            {
                throw new InvalidOperationException("The requested staging run is not active or has a different configuration.");
            }

            _staging[staging.RunId] = staging;
        }

        return Task.CompletedTask;
    }

    public Task PublishAsync(Guid runId, Guid snapshotId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var staging = GetPublishableStaging(runId, snapshotId);

            _previous = _current;
            _current = new SyncSnapshot(
                staging.SnapshotId,
                staging.RunId,
                staging.ConfigVersion,
                DateTimeOffset.UtcNow,
                staging.Stories,
                staging.Links,
                staging.Results,
                staging.Aggregates,
                staging.ConfiguredPlans);
            _snapshots[snapshotId] = _current;
            RetainCurrentAndPrevious();
            _staging.Remove(runId);
        }

        return Task.CompletedTask;
    }

    public Task PublishAndCompleteAsync(Guid runId, Guid snapshotId, SyncRunRecord completedRun, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var staging = GetPublishableStaging(runId, snapshotId);

            _previous = _current;
            _current = new SyncSnapshot(staging.SnapshotId, staging.RunId, staging.ConfigVersion, DateTimeOffset.UtcNow,
                staging.Stories, staging.Links, staging.Results, staging.Aggregates, staging.ConfiguredPlans);
            _snapshots[snapshotId] = _current;
            RetainCurrentAndPrevious();
            _staging.Remove(runId);
            _runs[completedRun.RunId] = completedRun;
        }

        return Task.CompletedTask;
    }

    public Task<SyncSnapshot?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(_current);
    }

    public Task<SyncSnapshot?> GetPreviousAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(_previous);
    }

    public Task CleanupAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            foreach (var run in _runs.Values.Where(run => run.Status != SyncExecutionStatus.Running &&
                                                           run.CompletedAt is not null &&
                                                           now - run.CompletedAt > TimeSpan.FromHours(24)).ToArray())
            {
                _staging.Remove(run.RunId);
            }

            var referencedRuns = _snapshots.Values.Select(value => value.RunId).ToHashSet();
            foreach (var run in _runs.Values.Where(run => run.AttemptedAt < now - TimeSpan.FromDays(180) && !referencedRuns.Contains(run.RunId)).ToArray())
            {
                _staging.Remove(run.RunId);
                _runs.Remove(run.RunId);
            }
        }

        return Task.CompletedTask;
    }

    private SyncStagingData GetPublishableStaging(Guid runId, Guid snapshotId)
    {
        if (!_runs.TryGetValue(runId, out var run) || run.Status != SyncExecutionStatus.Running ||
            !_staging.TryGetValue(runId, out var staging) || staging.SnapshotId != snapshotId ||
            staging.ConfigVersion != run.ConfigVersion)
        {
            throw new InvalidOperationException("The requested staging snapshot is not active.");
        }

        return staging;
    }
}

public static class TfsErrorSanitizer
{
    public static string Sanitize(string stage, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(exception);
        var errorCode = exception switch
        {
            TfsTimeoutException or TimeoutException => "TIMEOUT",
            HttpRequestException => "HTTP",
            JsonException => "JSON",
            TaskCanceledException => "TIMEOUT",
            InvalidOperationException => "INVALID",
            _ => "UNEXPECTED",
        };
        var normalizedStage = exception is SyncStageException staged ? staged.Stage : stage;
        return $"{normalizedStage.Trim().ToUpperInvariant()}_{errorCode}";
    }
}
