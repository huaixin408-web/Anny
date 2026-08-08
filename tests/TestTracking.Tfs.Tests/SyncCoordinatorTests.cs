using TestTracking.Domain;
using TestTracking.Tfs;

namespace TestTracking.Tfs.Tests;

public sealed class SyncCoordinatorTests
{
    [Fact]
    public async Task Failed_read_does_not_publish_or_leak_details()
    {
        var store = new InMemorySyncSnapshotStore();
        var client = new FakeReadClient { ThrowOnQuery = true };
        var configuration = Configuration();
        var coordinator = new SyncCoordinator(client, new InMemorySyncLeaseProvider(), store);

        var result = await coordinator.RunAsync(configuration);

        Assert.Equal(SyncExecutionStatus.Failed, result.Status);
        Assert.Null(await store.GetCurrentAsync());
        Assert.DoesNotContain("authorization", result.SanitizedError ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", result.SanitizedError ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Successful_runs_rotate_current_and_previous_and_bind_config_version()
    {
        var store = new InMemorySyncSnapshotStore();
        var client = new FakeReadClient();
        var coordinator = new SyncCoordinator(client, new InMemorySyncLeaseProvider(), store);

        var first = await coordinator.RunAsync(Configuration());
        var secondConfig = Configuration();
        var second = await coordinator.RunAsync(secondConfig);

        Assert.True(first.IsPublished);
        Assert.True(second.IsPublished);
        Assert.Equal(secondConfig.ConfigVersion, (await store.GetCurrentAsync())!.ConfigVersion);
        Assert.Equal(first.SnapshotId, (await store.GetPreviousAsync())!.SnapshotId);
    }

    [Fact]
    public async Task Stories_missing_from_scope_are_historical_until_they_reappear()
    {
        var store = new InMemorySyncSnapshotStore();
        var client = new HistoryReadClient();
        var coordinator = new SyncCoordinator(client, new InMemorySyncLeaseProvider(), store);
        var configuration = Configuration();

        await coordinator.RunAsync(configuration);
        await coordinator.RunAsync(configuration);
        var historical = Assert.Single((await store.GetCurrentAsync())!.Stories);
        Assert.True(historical.IsHistorical);

        await coordinator.RunAsync(configuration);
        var active = Assert.Single((await store.GetCurrentAsync())!.Stories);
        Assert.False(active.IsHistorical);
    }

    [Fact]
    public async Task Historical_results_are_deduplicated_before_stage_and_publish()
    {
        var store = new InMemorySyncSnapshotStore();
        var client = new HistoricalResultClient();
        var coordinator = new SyncCoordinator(client, new InMemorySyncLeaseProvider(), store);
        var configuration = new TfsSyncConfiguration(
            Guid.NewGuid(),
            [new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area", "Iteration")],
            [new TfsTestPlanSelection(7, Guid.NewGuid(), Guid.NewGuid())]);

        var first = await coordinator.RunAsync(configuration);
        var second = await coordinator.RunAsync(configuration);

        Assert.True(first.IsPublished);
        Assert.True(second.IsPublished);
        var current = await store.GetCurrentAsync();
        Assert.Single(current!.Results);
        Assert.True(Assert.Single(current.Stories).IsHistorical);
    }

    [Fact]
    public async Task Caller_cancellation_completes_run_as_cancelled_and_rethrows()
    {
        var store = new InMemorySyncSnapshotStore();
        var coordinator = new SyncCoordinator(new CancellationReadClient(), new InMemorySyncLeaseProvider(), store);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => coordinator.RunAsync(Configuration(), cancellation.Token));

        Assert.Equal(SyncExecutionStatus.Cancelled, Assert.Single(store.Runs).Status);
        Assert.Null(await store.GetCurrentAsync());
    }

    [Fact]
    public async Task Http_timeout_completes_run_as_failed_without_publishing()
    {
        var store = new InMemorySyncSnapshotStore();
        var coordinator = new SyncCoordinator(new TimeoutReadClient(), new InMemorySyncLeaseProvider(), store);

        var result = await coordinator.RunAsync(Configuration());

        Assert.Equal(SyncExecutionStatus.Failed, result.Status);
        Assert.Equal("SYNC_TIMEOUT", result.SanitizedError);
        Assert.Equal(SyncExecutionStatus.Failed, Assert.Single(store.Runs).Status);
        Assert.Null(await store.GetCurrentAsync());
    }

    [Fact]
    public async Task Cleanup_failures_after_publish_do_not_change_success_or_complete_again()
    {
        foreach (var cleanupException in new Exception[]
        {
            new OperationCanceledException("maintenance cancellation"),
            new InvalidOperationException("maintenance failure"),
        })
        {
            using var cancellation = new CancellationTokenSource();
            var store = new CleanupFailingStore(cancellation, cleanupException);
            var coordinator = new SyncCoordinator(new FakeReadClient(), new InMemorySyncLeaseProvider(), store);

            var result = await coordinator.RunAsync(Configuration(), cancellation.Token);

            Assert.Equal(SyncExecutionStatus.Succeeded, result.Status);
            Assert.Equal(SyncExecutionStatus.Succeeded, Assert.Single(store.Inner.Runs).Status);
            Assert.Equal(1, store.CompleteRunCalls);
            Assert.Equal(1, store.CleanupCalls);
            Assert.Equal(CancellationToken.None, store.CleanupToken);
        }
    }

    private static TfsSyncConfiguration Configuration() => new(
        Guid.NewGuid(),
        [new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area", "Iteration")],
        []);

    private class FakeReadClient : ITfsReadClient
    {
        public bool ThrowOnQuery { get; init; }
        public virtual Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default) => Task.FromResult(new TfsCapabilities(true, "2022", true, true, true, true, []));
        public virtual Task<IReadOnlyList<TfsStory>> QueryStories(IReadOnlyCollection<TfsScope> scopes, CancellationToken cancellationToken = default)
        {
            if (ThrowOnQuery) throw new HttpRequestException("https://secret.example/?token=authorization");
            var scope = scopes.Single();
            return Task.FromResult<IReadOnlyList<TfsStory>>([new TfsStory(TfsStableKey.Create(scope.CollectionId, scope.ProjectId, 1), "Story", "Active", DateTimeOffset.UtcNow, new Dictionary<string, object?>(), [], [], new HashSet<Guid> { scope.ScopeId })]);
        }
        public Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisions(TfsStableKey storyKey, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsStoryRevision>>([]);
        public Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCases(IReadOnlyCollection<TfsStableKey> storyKeys, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsWorkItemLink>>([]);
        public Task<IReadOnlyList<TfsTestResult>> GetTestResults(TfsTestPlanSelection plan, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsTestResult>>([]);
        public Task<TfsIterationDates?> GetIterationDates(TfsScope scope, CancellationToken cancellationToken = default) => Task.FromResult<TfsIterationDates?>(null);
    }

    private sealed class HistoryReadClient : ITfsReadClient
    {
        private int _queries;

        public Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default) => Task.FromResult(new TfsCapabilities(true, "2022", true, true, true, true, []));

        public Task<IReadOnlyList<TfsStory>> QueryStories(IReadOnlyCollection<TfsScope> scopes, CancellationToken cancellationToken = default)
        {
            var scope = scopes.Single();
            if (Interlocked.Increment(ref _queries) == 2)
            {
                return Task.FromResult<IReadOnlyList<TfsStory>>([]);
            }

            return Task.FromResult<IReadOnlyList<TfsStory>>([new TfsStory(
                TfsStableKey.Create(scope.CollectionId, scope.ProjectId, 1),
                "Story",
                "Active",
                DateTimeOffset.UtcNow,
                new Dictionary<string, object?>(),
                [],
                [],
                new HashSet<Guid> { scope.ScopeId })]);
        }

        public Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisions(TfsStableKey storyKey, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsStoryRevision>>([]);
        public Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCases(IReadOnlyCollection<TfsStableKey> storyKeys, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsWorkItemLink>>([]);
        public Task<IReadOnlyList<TfsTestResult>> GetTestResults(TfsTestPlanSelection plan, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsTestResult>>([]);
        public Task<TfsIterationDates?> GetIterationDates(TfsScope scope, CancellationToken cancellationToken = default) => Task.FromResult<TfsIterationDates?>(null);
    }

    private sealed class HistoricalResultClient : ITfsReadClient
    {
        private int _queries;
        private readonly Guid _collection = Guid.NewGuid();
        private readonly Guid _project = Guid.NewGuid();
        private readonly Guid _testProject = Guid.NewGuid();
        private readonly TfsStableKey _testCase;

        public HistoricalResultClient()
        {
            _testCase = TfsStableKey.Create(_collection, _testProject, 42);
        }

        public Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default) => Task.FromResult(new TfsCapabilities(true, "2022", true, true, true, true, []));

        public Task<IReadOnlyList<TfsStory>> QueryStories(IReadOnlyCollection<TfsScope> scopes, CancellationToken cancellationToken = default)
        {
            var scope = scopes.Single();
            return Interlocked.Increment(ref _queries) == 1
                ? Task.FromResult<IReadOnlyList<TfsStory>>([new TfsStory(
                    TfsStableKey.Create(scope.CollectionId, scope.ProjectId, 1),
                    "Story",
                    "Active",
                    DateTimeOffset.UtcNow,
                    new Dictionary<string, object?>(),
                    [],
                    [_testCase],
                    new HashSet<Guid> { scope.ScopeId })])
                : Task.FromResult<IReadOnlyList<TfsStory>>([]);
        }

        public Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisions(TfsStableKey storyKey, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsStoryRevision>>([]);

        public Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCases(IReadOnlyCollection<TfsStableKey> storyKeys, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsWorkItemLink>>([]);

        public Task<IReadOnlyList<TfsTestResult>> GetTestResults(TfsTestPlanSelection plan, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TfsTestResult>>([new TfsTestResult(_testCase, plan.PlanId, 100, TestOutcome.Passed, DateTimeOffset.UtcNow, 42)]);

        public Task<TfsIterationDates?> GetIterationDates(TfsScope scope, CancellationToken cancellationToken = default) => Task.FromResult<TfsIterationDates?>(null);
    }

    private sealed class CancellationReadClient : FakeReadClient
    {
        public override Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default) =>
            Task.FromException<TfsCapabilities>(new OperationCanceledException(cancellationToken));
    }

    private sealed class TimeoutReadClient : FakeReadClient
    {
        public override Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default) =>
            Task.FromException<TfsCapabilities>(new TaskCanceledException("simulated timeout"));
    }

    private sealed class CleanupFailingStore(
        CancellationTokenSource cancellation,
        Exception cleanupException) : ISyncSnapshotStore
    {
        public InMemorySyncSnapshotStore Inner { get; } = new();
        public int CompleteRunCalls { get; private set; }
        public int CleanupCalls { get; private set; }
        public CancellationToken CleanupToken { get; private set; }

        public Task StartRunAsync(SyncRunRecord run, CancellationToken cancellationToken = default) =>
            Inner.StartRunAsync(run, cancellationToken);

        public Task CompleteRunAsync(SyncRunRecord run, CancellationToken cancellationToken = default)
        {
            CompleteRunCalls++;
            return Inner.CompleteRunAsync(run, cancellationToken);
        }

        public Task StageAsync(SyncStagingData staging, CancellationToken cancellationToken = default) =>
            Inner.StageAsync(staging, cancellationToken);

        public Task PublishAsync(Guid runId, Guid snapshotId, CancellationToken cancellationToken = default) =>
            Inner.PublishAsync(runId, snapshotId, cancellationToken);

        public async Task PublishAndCompleteAsync(
            Guid runId,
            Guid snapshotId,
            SyncRunRecord completedRun,
            CancellationToken cancellationToken = default)
        {
            await Inner.PublishAsync(runId, snapshotId, cancellationToken);
            await CompleteRunAsync(completedRun, cancellationToken);
            cancellation.Cancel();
        }

        public Task<SyncSnapshot?> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Inner.GetCurrentAsync(cancellationToken);

        public Task<SyncSnapshot?> GetPreviousAsync(CancellationToken cancellationToken = default) =>
            Inner.GetPreviousAsync(cancellationToken);

        public Task CleanupAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
        {
            CleanupCalls++;
            CleanupToken = cancellationToken;
            throw cleanupException;
        }
    }
}
