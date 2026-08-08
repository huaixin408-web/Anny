using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TestTracking.Domain;
using TestTracking.Tfs;

namespace TestTracking.Infrastructure.Persistence;

/// <summary>EF-backed staging and publication store. Publish changes current/previous in one transaction.</summary>
public sealed class EfSyncSnapshotStore : ISyncSnapshotStore
{
    private readonly TrackingDbContext _context;

    public EfSyncSnapshotStore(TrackingDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task StartRunAsync(SyncRunRecord run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        _context.SyncRuns.Add(new SyncRunEntity
        {
            RunId = run.RunId,
            ConfigVersion = run.ConfigVersion,
            AttemptedAt = run.AttemptedAt,
            CompletedAt = run.CompletedAt,
            Status = ToEntityStatus(run.Status),
            SanitizedError = run.SanitizedError,
            Counts = JsonSerializer.Serialize(run.Counts),
            ConfiguredPlanIdsJson = "[]",
        });
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task CompleteRunAsync(SyncRunRecord run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        var entity = await _context.SyncRuns.SingleAsync(value => value.RunId == run.RunId, cancellationToken).ConfigureAwait(false);
        entity.CompletedAt = run.CompletedAt;
        entity.Status = ToEntityStatus(run.Status);
        entity.SanitizedError = run.SanitizedError;
        entity.Counts = JsonSerializer.Serialize(run.Counts);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StageAsync(SyncStagingData staging, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(staging);
        var run = await _context.SyncRuns.SingleAsync(value => value.RunId == staging.RunId, cancellationToken).ConfigureAwait(false);
        if (run.Status != SyncRunStatus.Running || run.ConfigVersion != staging.ConfigVersion)
        {
            throw new InvalidOperationException("The requested staging run is not active or has a different configuration.");
        }

        _context.StagingStories.RemoveRange(_context.StagingStories.Where(value => value.RunId == staging.RunId && value.SnapshotId == staging.SnapshotId));
        _context.StagingTestCases.RemoveRange(_context.StagingTestCases.Where(value => value.RunId == staging.RunId && value.SnapshotId == staging.SnapshotId));
        _context.StagingStoryTestCaseLinks.RemoveRange(_context.StagingStoryTestCaseLinks.Where(value => value.RunId == staging.RunId && value.SnapshotId == staging.SnapshotId));
        _context.StagingTestResults.RemoveRange(_context.StagingTestResults.Where(value => value.RunId == staging.RunId && value.SnapshotId == staging.SnapshotId));

        foreach (var story in staging.Stories)
        {
            _context.StagingStories.Add(ToStagingStory(story, staging));
        }

        var historicalStories = staging.Stories
            .Where(value => value.IsHistorical)
            .Select(value => value.Key)
            .ToHashSet();
        foreach (var key in staging.Links.Select(value => value.TestCaseKey).Distinct())
        {
            _context.StagingTestCases.Add(new StagingTestCaseEntity
            {
                SnapshotId = staging.SnapshotId,
                RunId = staging.RunId,
                CollectionId = key.CollectionId,
                ProjectId = key.ProjectId,
                WorkItemId = key.WorkItemId,
                IsHistorical = staging.Links
                    .Where(value => value.TestCaseKey == key)
                    .All(value => historicalStories.Contains(value.StoryKey)),
            });
        }

        foreach (var link in staging.Links)
        {
            _context.StagingStoryTestCaseLinks.Add(new StagingStoryTestCaseLinkEntity
            {
                SnapshotId = staging.SnapshotId,
                RunId = staging.RunId,
                StoryCollectionId = link.StoryKey.CollectionId,
                StoryProjectId = link.StoryKey.ProjectId,
                StoryWorkItemId = link.StoryKey.WorkItemId,
                TestCaseCollectionId = link.TestCaseKey.CollectionId,
                TestCaseProjectId = link.TestCaseKey.ProjectId,
                TestCaseWorkItemId = link.TestCaseKey.WorkItemId,
            });
        }

        foreach (var result in staging.Results)
        {
            _context.StagingTestResults.Add(new StagingTestResultEntity
            {
                SnapshotId = staging.SnapshotId,
                RunId = staging.RunId,
                CollectionId = result.TestCaseKey.CollectionId,
                ProjectId = result.TestCaseKey.ProjectId,
                TestCaseId = result.TestCaseKey.WorkItemId,
                PlanId = result.TestPlanId,
                ResultId = result.ResultId,
                Outcome = result.Outcome.ToString(),
                CompletedDate = result.CompletedDate,
            });
        }

        run.StageCompleted = true;
        run.StagedSnapshotId = staging.SnapshotId;
        run.ConfiguredPlanIdsJson = JsonSerializer.Serialize(staging.ConfiguredPlans);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task PublishAsync(Guid runId, Guid snapshotId, CancellationToken cancellationToken = default)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        try
        {
            transaction = await TryBeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PublishCoreAsync(runId, snapshotId, cancellationToken).ConfigureAwait(false);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await RollbackAndClearAsync(transaction).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public async Task PublishAndCompleteAsync(Guid runId, Guid snapshotId, SyncRunRecord completedRun, CancellationToken cancellationToken = default)
    {
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction = null;
        try
        {
            transaction = await TryBeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await PublishCoreAsync(runId, snapshotId, cancellationToken, saveChanges: false).ConfigureAwait(false);
            var run = await _context.SyncRuns.SingleAsync(value => value.RunId == runId, cancellationToken).ConfigureAwait(false);
            run.CompletedAt = completedRun.CompletedAt;
            run.Status = ToEntityStatus(completedRun.Status);
            run.SanitizedError = completedRun.SanitizedError;
            run.Counts = JsonSerializer.Serialize(completedRun.Counts);
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            await RollbackAndClearAsync(transaction).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task PublishCoreAsync(Guid runId, Guid snapshotId, CancellationToken cancellationToken, bool saveChanges = true)
    {
        var run = await _context.SyncRuns.SingleOrDefaultAsync(value => value.RunId == runId, cancellationToken).ConfigureAwait(false);
        if (run is null || run.Status != SyncRunStatus.Running || !run.StageCompleted || run.StagedSnapshotId != snapshotId)
        {
            throw new InvalidOperationException("The requested staging snapshot is not active.");
        }

        var staging = await _context.StagingStories.Where(value => value.SnapshotId == snapshotId && value.RunId == runId).ToListAsync(cancellationToken).ConfigureAwait(false);

        var obsoleteSnapshots = await _context.PublishedSnapshots.Where(value => !value.IsCurrent).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var obsolete in obsoleteSnapshots)
        {
            await DeletePublishedChildrenAsync(obsolete.SnapshotId, cancellationToken).ConfigureAwait(false);
            _context.PublishedSnapshots.Remove(obsolete);
        }

        var current = await _context.PublishedSnapshots.Where(value => value.IsCurrent).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var value in current)
        {
            value.IsCurrent = false;
            value.IsPrevious = true;
        }

        _context.PublishedSnapshots.Add(new PublishedSnapshotEntity
        {
            SnapshotId = snapshotId,
            RunId = runId,
            ConfigVersion = run.ConfigVersion,
            PublishedAt = DateTimeOffset.UtcNow,
            IsCurrent = true,
            IsPrevious = false,
            ConfiguredPlanIdsJson = run.ConfiguredPlanIdsJson,
        });

        _context.PublishedStories.AddRange(staging.Select(ClonePublishedStory));
        var cases = await _context.StagingTestCases.Where(value => value.SnapshotId == snapshotId && value.RunId == runId).AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        _context.PublishedTestCases.AddRange(cases.Select(value => new PublishedTestCaseEntity
        {
            SnapshotId = snapshotId, RunId = runId, CollectionId = value.CollectionId, ProjectId = value.ProjectId, WorkItemId = value.WorkItemId, IsHistorical = value.IsHistorical,
        }));
        var links = await _context.StagingStoryTestCaseLinks.Where(value => value.SnapshotId == snapshotId && value.RunId == runId).AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        _context.PublishedStoryTestCaseLinks.AddRange(links.Select(value => new PublishedStoryTestCaseLinkEntity
        {
            SnapshotId = snapshotId, RunId = runId, StoryCollectionId = value.StoryCollectionId, StoryProjectId = value.StoryProjectId, StoryWorkItemId = value.StoryWorkItemId,
            TestCaseCollectionId = value.TestCaseCollectionId, TestCaseProjectId = value.TestCaseProjectId, TestCaseWorkItemId = value.TestCaseWorkItemId, Relation = value.Relation,
        }));
        var results = await _context.StagingTestResults.Where(value => value.SnapshotId == snapshotId && value.RunId == runId).AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        _context.PublishedTestResults.AddRange(results.Select(value => new PublishedTestResultEntity
        {
            SnapshotId = snapshotId, RunId = runId, CollectionId = value.CollectionId, ProjectId = value.ProjectId, TestCaseId = value.TestCaseId, PlanId = value.PlanId, ResultId = value.ResultId,
            Outcome = value.Outcome, CompletedDate = value.CompletedDate,
        }));
        _context.StagingStories.RemoveRange(_context.StagingStories.Where(value => value.SnapshotId == snapshotId && value.RunId == runId));
        _context.StagingTestCases.RemoveRange(_context.StagingTestCases.Where(value => value.SnapshotId == snapshotId && value.RunId == runId));
        _context.StagingStoryTestCaseLinks.RemoveRange(_context.StagingStoryTestCaseLinks.Where(value => value.SnapshotId == snapshotId && value.RunId == runId));
        _context.StagingTestResults.RemoveRange(_context.StagingTestResults.Where(value => value.SnapshotId == snapshotId && value.RunId == runId));
        run.StageCompleted = false;
        run.StagedSnapshotId = null;
        if (saveChanges)
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public Task<SyncSnapshot?> GetCurrentAsync(CancellationToken cancellationToken = default) => LoadSnapshotAsync(true, cancellationToken);

    public Task<SyncSnapshot?> GetPreviousAsync(CancellationToken cancellationToken = default) => LoadSnapshotAsync(false, cancellationToken);

    public async Task CleanupAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var endedRuns = await _context.SyncRuns.Where(value => value.Status != SyncRunStatus.Running && value.CompletedAt < now.AddHours(-24)).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var run in endedRuns)
        {
            _context.StagingStories.RemoveRange(_context.StagingStories.Where(value => value.RunId == run.RunId));
            _context.StagingTestCases.RemoveRange(_context.StagingTestCases.Where(value => value.RunId == run.RunId));
            _context.StagingStoryTestCaseLinks.RemoveRange(_context.StagingStoryTestCaseLinks.Where(value => value.RunId == run.RunId));
            _context.StagingTestResults.RemoveRange(_context.StagingTestResults.Where(value => value.RunId == run.RunId));
        }

        var referencedRuns = await _context.PublishedSnapshots.Where(value => value.IsCurrent || value.IsPrevious).Select(value => value.RunId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var oldRuns = await _context.SyncRuns.Where(value => value.AttemptedAt < now.AddDays(-180) && !referencedRuns.Contains(value.RunId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var run in oldRuns)
        {
            _context.StagingStories.RemoveRange(_context.StagingStories.Where(value => value.RunId == run.RunId));
            _context.StagingTestCases.RemoveRange(_context.StagingTestCases.Where(value => value.RunId == run.RunId));
            _context.StagingStoryTestCaseLinks.RemoveRange(_context.StagingStoryTestCaseLinks.Where(value => value.RunId == run.RunId));
            _context.StagingTestResults.RemoveRange(_context.StagingTestResults.Where(value => value.RunId == run.RunId));
        }
        _context.SyncRuns.RemoveRange(oldRuns);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<SyncSnapshot?> LoadSnapshotAsync(bool current, CancellationToken cancellationToken)
    {
        var entity = await _context.PublishedSnapshots.AsNoTracking().Where(value => current ? value.IsCurrent : value.IsPrevious).OrderByDescending(value => value.PublishedAt).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        var stories = await _context.PublishedStories.AsNoTracking().Where(value => value.SnapshotId == entity.SnapshotId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var links = await _context.PublishedStoryTestCaseLinks.AsNoTracking().Where(value => value.SnapshotId == entity.SnapshotId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var results = await _context.PublishedTestResults.AsNoTracking().Where(value => value.SnapshotId == entity.SnapshotId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var domainLinks = links.Select(value => new StoryTestCaseLink(
            TfsStableKey.Create(value.StoryCollectionId, value.StoryProjectId, value.StoryWorkItemId),
            TfsStableKey.Create(value.TestCaseCollectionId, value.TestCaseProjectId, value.TestCaseWorkItemId))).ToArray();
        var tfsResults = results.Select(value => new TfsTestResult(
            TfsStableKey.Create(value.CollectionId, value.ProjectId, value.TestCaseId), value.PlanId, value.ResultId,
            Enum.TryParse<TestOutcome>(value.Outcome, out var outcome) ? outcome : TestOutcome.Unspecified, value.CompletedDate, value.TestCaseId)).ToArray();
        var domainResults = tfsResults.Select(value => new TestCaseResult(value.TestCaseKey, value.TestPlanId, value.ResultId, value.Outcome, value.CompletedDate)).ToArray();
        var configuredPlans = DeserializeIntSet(entity.ConfiguredPlanIdsJson);
        var storyValues = stories.Select(value => new TfsStory(
            TfsStableKey.Create(value.CollectionId, value.ProjectId, value.WorkItemId), value.Title, value.State, value.ChangedDate,
            DeserializeFields(value.FieldsJson), DeserializeRelations(value.RelationsJson), domainLinks.Where(link => link.StoryKey == TfsStableKey.Create(value.CollectionId, value.ProjectId, value.WorkItemId)).Select(link => link.TestCaseKey).ToArray(),
            DeserializeGuids(value.ScopeIdsJson), value.EnteredMappedCompletedAt,
            value.IterationPath is null ? null : new TfsIterationDates(value.IterationPath, value.IterationStartDate, value.IterationFinishDate),
            value.IsHistorical)).ToArray();
        var aggregates = storyValues
            .Where(value => !value.IsHistorical)
            .ToDictionary(value => value.Key, value => TestCaseAggregator.Aggregate(value.Key, domainLinks, domainResults, configuredPlans));
        return new SyncSnapshot(entity.SnapshotId, entity.RunId, entity.ConfigVersion, entity.PublishedAt, storyValues, domainLinks, tfsResults, aggregates, DeserializeIntSet(entity.ConfiguredPlanIdsJson));
    }

    private static StagingStoryEntity ToStagingStory(TfsStory story, SyncStagingData staging) => new()
    {
        SnapshotId = staging.SnapshotId, RunId = staging.RunId, CollectionId = story.Key.CollectionId, ProjectId = story.Key.ProjectId, WorkItemId = story.Key.WorkItemId,
        Title = story.Title, State = story.State, ChangedDate = story.ChangedDate, EnteredMappedCompletedAt = story.EnteredMappedCompletedAt,
        IsHistorical = story.IsHistorical, FieldsJson = JsonSerializer.Serialize(story.Fields),
        ScopeIdsJson = JsonSerializer.Serialize(story.ScopeIds),
        RelationsJson = SerializeRelations(story.Relations),
        IterationStartDate = story.IterationDates?.StartDate,
        IterationFinishDate = story.IterationDates?.FinishDate,
        AreaPath = story.Fields.TryGetValue("System.AreaPath", out var area) ? Convert.ToString(area) : null,
        IterationPath = story.Fields.TryGetValue("System.IterationPath", out var iteration) ? Convert.ToString(iteration) : null,
    };

    private static PublishedStoryEntity ClonePublishedStory(StagingStoryEntity value) => new()
    {
        SnapshotId = value.SnapshotId, RunId = value.RunId, CollectionId = value.CollectionId, ProjectId = value.ProjectId, WorkItemId = value.WorkItemId,
        Title = value.Title, State = value.State, AreaPath = value.AreaPath, IterationPath = value.IterationPath, ChangedDate = value.ChangedDate,
        EnteredMappedCompletedAt = value.EnteredMappedCompletedAt, IsHistorical = value.IsHistorical, FieldsJson = value.FieldsJson,
        ScopeIdsJson = value.ScopeIdsJson, RelationsJson = value.RelationsJson,
        IterationStartDate = value.IterationStartDate, IterationFinishDate = value.IterationFinishDate,
    };

    private static IReadOnlyDictionary<string, object?> DeserializeFields(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateObject().ToDictionary(value => value.Name, value => (object?)value.Value.Clone(), StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static string SerializeRelations(IEnumerable<TfsWorkItemLink> relations) => JsonSerializer.Serialize(relations.Select(value => new
    {
        value.Relation,
        CollectionId = value.Target.CollectionId,
        ProjectId = value.Target.ProjectId,
        WorkItemId = value.Target.WorkItemId,
    }));

    private static IReadOnlyList<TfsWorkItemLink> DeserializeRelations(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateArray().Select(value => new TfsWorkItemLink(
                value.GetProperty("Relation").GetString() ?? string.Empty,
                TfsStableKey.Create(value.GetProperty("CollectionId").GetGuid(), value.GetProperty("ProjectId").GetGuid(), value.GetProperty("WorkItemId").GetInt32()))).ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlySet<Guid> DeserializeGuids(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateArray().Select(value => value.GetGuid()).ToHashSet();
        }
        catch (JsonException)
        {
            return new HashSet<Guid>();
        }
    }

    private static IReadOnlySet<int> DeserializeIntSet(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.EnumerateArray().Select(value => value.GetInt32()).ToHashSet();
        }
        catch (JsonException)
        {
            return new HashSet<int>();
        }
    }

    private async Task DeletePublishedChildrenAsync(Guid snapshotId, CancellationToken cancellationToken)
    {
        _context.PublishedStories.RemoveRange(_context.PublishedStories.Where(value => value.SnapshotId == snapshotId));
        _context.PublishedTestCases.RemoveRange(_context.PublishedTestCases.Where(value => value.SnapshotId == snapshotId));
        _context.PublishedStoryTestCaseLinks.RemoveRange(_context.PublishedStoryTestCaseLinks.Where(value => value.SnapshotId == snapshotId));
        _context.PublishedTestResults.RemoveRange(_context.PublishedTestResults.Where(value => value.SnapshotId == snapshotId));
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task RollbackAndClearAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction)
    {
        try
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _context.ChangeTracker.Clear();
        }
    }

    private static SyncRunStatus ToEntityStatus(SyncExecutionStatus status) => status switch
    {
        SyncExecutionStatus.Succeeded => SyncRunStatus.Succeeded,
        SyncExecutionStatus.Failed => SyncRunStatus.Failed,
        SyncExecutionStatus.Skipped => SyncRunStatus.Skipped,
        _ => SyncRunStatus.Running,
    };

    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> TryBeginTransactionAsync(CancellationToken cancellationToken)
    {
        if (_context.Database.ProviderName?.Contains("InMemory", StringComparison.OrdinalIgnoreCase) == true)
        {
            return null;
        }

        return await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
    }
}
