using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TestTracking.Domain;
using TestTracking.Infrastructure.Persistence;
using TestTracking.Tfs;

namespace TestTracking.Infrastructure.Tests;

public sealed class TfsSnapshotStoreTests
{
    [Fact]
    public async Task Sync_snapshot_entities_are_excluded_from_audit_events()
    {
        await using var context = TestContextFactory.Create();
        var store = new EfSyncSnapshotStore(context);
        var runId = Guid.NewGuid();
        var configVersion = Guid.NewGuid();
        var scope = new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area", "Iteration");
        var story = new TfsStory(
            TfsStableKey.Create(scope.CollectionId, scope.ProjectId, 1),
            "Story",
            "Active",
            null,
            new Dictionary<string, object?>(),
            [],
            [],
            new HashSet<Guid> { scope.ScopeId });

        await store.StartRunAsync(new SyncRunRecord(runId, configVersion, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(Guid.NewGuid(), runId, configVersion, [story], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));

        Assert.Empty(await context.QueryAuditEvents().ToListAsync());
    }

    [Fact]
    public async Task Malformed_persisted_snapshot_json_fails_load_explicitly()
    {
        await using var context = TestContextFactory.Create();
        var runId = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        context.SyncRuns.Add(new SyncRunEntity
        {
            RunId = runId,
            ConfigVersion = Guid.NewGuid(),
            AttemptedAt = DateTimeOffset.UtcNow,
            Status = SyncRunStatus.Succeeded,
        });
        context.PublishedSnapshots.Add(new PublishedSnapshotEntity
        {
            SnapshotId = snapshotId,
            RunId = runId,
            ConfigVersion = Guid.NewGuid(),
            PublishedAt = DateTimeOffset.UtcNow,
            IsCurrent = true,
            IsPrevious = false,
        });
        context.PublishedStories.Add(new PublishedStoryEntity
        {
            SnapshotId = snapshotId,
            RunId = runId,
            CollectionId = collection,
            ProjectId = project,
            WorkItemId = 1,
            FieldsJson = "1",
            ScopeIdsJson = "[]",
            RelationsJson = "[]",
        });
        await context.SaveChangesAsync();

        await Assert.ThrowsAsync<PersistenceDataException>(() => new EfSyncSnapshotStore(context).GetCurrentAsync());
    }

    [Fact]
    public async Task Factory_backed_store_uses_isolated_context_per_operation()
    {
        var database = Guid.NewGuid().ToString();
        var factory = new CountingContextFactory(database);
        var store = new EfSyncSnapshotStore(factory);
        var runId = Guid.NewGuid();
        var configVersion = Guid.NewGuid();

        await store.StartRunAsync(new SyncRunRecord(runId, configVersion, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(Guid.NewGuid(), runId, configVersion, [], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));
        Assert.Null(await store.GetCurrentAsync());

        Assert.True(factory.Created >= 3);
    }

    [Fact]
    public void Staging_keys_include_run_id_and_reference_the_run()
    {
        using var context = TestContextFactory.Create();
        foreach (var type in new[]
                 {
                     typeof(StagingStoryEntity),
                     typeof(StagingTestCaseEntity),
                     typeof(StagingStoryTestCaseLinkEntity),
                     typeof(StagingTestResultEntity),
                 })
        {
            var entity = context.Model.FindEntityType(type)!;
            Assert.Contains("RunId", entity.FindPrimaryKey()!.Properties.Select(property => property.Name));
            Assert.Contains(entity.GetForeignKeys(), foreignKey => foreignKey.PrincipalEntityType.ClrType == typeof(SyncRunEntity));
        }
    }

    [Fact]
    public async Task Publish_requires_the_staged_snapshot_marker_and_replay_is_rejected_but_empty_is_valid()
    {
        await using var context = TestContextFactory.Create();
        var store = new EfSyncSnapshotStore(context);
        var runId = Guid.NewGuid();
        var config = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        await store.StartRunAsync(new SyncRunRecord(runId, config, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(snapshotId, runId, config, [], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PublishAsync(runId, Guid.NewGuid()));
        Assert.Null(await store.GetCurrentAsync());

        await store.PublishAndCompleteAsync(runId, snapshotId, new SyncRunRecord(runId, config, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SyncExecutionStatus.Succeeded, null, new Dictionary<string, int>()));
        Assert.NotNull(await store.GetCurrentAsync());
        Assert.Empty((await store.GetCurrentAsync())!.Stories);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PublishAsync(runId, snapshotId));
    }

    [Fact]
    public async Task Failed_publish_clears_tracking_and_leaves_staging_for_a_retry()
    {
        var database = Guid.NewGuid().ToString();
        var runId = Guid.NewGuid();
        var config = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var story = new TfsStory(
            TfsStableKey.Create(collection, project, 1),
            "Story",
            "Active",
            DateTimeOffset.UtcNow,
            new Dictionary<string, object?>(),
            [],
            [],
            new HashSet<Guid>());

        await using (var setupContext = TestContextFactory.Create(database))
        {
            var setupStore = new EfSyncSnapshotStore(setupContext);
            await setupStore.StartRunAsync(new SyncRunRecord(runId, config, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
            await setupStore.StageAsync(new SyncStagingData(snapshotId, runId, config, [story], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));
        }

        var failingOptions = new DbContextOptionsBuilder<TrackingDbContext>()
            .UseInMemoryDatabase(database)
            .AddInterceptors(new ThrowOnceSaveChangesInterceptor())
            .Options;
        await using (var failingContext = new TrackingDbContext(failingOptions, new StubActorAccessor(), new StubRequestAccessor(), new StubTimeProvider()))
        {
            var failingStore = new EfSyncSnapshotStore(failingContext);
            await Assert.ThrowsAsync<InvalidOperationException>(() => failingStore.PublishAndCompleteAsync(
                runId,
                snapshotId,
                new SyncRunRecord(runId, config, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SyncExecutionStatus.Succeeded, null, new Dictionary<string, int>())));
            Assert.Empty(failingContext.ChangeTracker.Entries());
        }

        await using var verifyContext = TestContextFactory.Create(database);
        Assert.Null(await new EfSyncSnapshotStore(verifyContext).GetCurrentAsync());
        Assert.Single(verifyContext.StagingStories);
        var persistedRun = Assert.Single(verifyContext.SyncRuns);
        Assert.Equal(SyncRunStatus.Running, persistedRun.Status);
        Assert.True(persistedRun.StageCompleted);
        Assert.Equal(snapshotId, persistedRun.StagedSnapshotId);
    }

    [Fact]
    public async Task Round_trip_preserves_scope_iteration_relations_and_configured_plans()
    {
        await using var context = TestContextFactory.Create();
        var store = new EfSyncSnapshotStore(context);
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var storyKey = TfsStableKey.Create(collection, project, 10);
        var testKey = TfsStableKey.Create(collection, project, 20);
        var scope = new TfsScope(collection, project, "Area", "Iteration", Guid.NewGuid());
        var story = new TfsStory(
            storyKey,
            "Story",
            "Done",
            DateTimeOffset.UtcNow,
            new Dictionary<string, object?> { ["System.AreaPath"] = "Area", ["System.IterationPath"] = "Iteration" },
            [new TfsWorkItemLink("System.LinkTypes.TestedBy", testKey)],
            [testKey],
            new HashSet<Guid> { scope.ScopeId },
            DateTimeOffset.UtcNow,
            new TfsIterationDates("Iteration", new DateOnly(2026, 1, 1), new DateOnly(2026, 3, 31)));
        var runId = Guid.NewGuid();
        var config = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        await store.StartRunAsync(new SyncRunRecord(runId, config, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(snapshotId, runId, config, [story], [new StoryTestCaseLink(storyKey, testKey)], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int> { 9 }));
        await store.PublishAndCompleteAsync(runId, snapshotId, new SyncRunRecord(runId, config, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SyncExecutionStatus.Succeeded, null, new Dictionary<string, int>()));

        var loaded = await store.GetCurrentAsync();

        Assert.NotNull(loaded);
        Assert.Equal(new HashSet<int> { 9 }, loaded!.ConfiguredPlans);
        var loadedStory = Assert.Single(loaded.Stories);
        Assert.Equal(story.ScopeIds, loadedStory.ScopeIds);
        Assert.Equal(story.IterationDates, loadedStory.IterationDates);
        Assert.Equal(story.Relations, loadedStory.Relations);
        Assert.Single(loaded.Links);
    }

    [Fact]
    public async Task Stage_does_not_delete_another_run_with_the_same_snapshot_id()
    {
        await using var context = TestContextFactory.Create();
        var store = new EfSyncSnapshotStore(context);
        var collection = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        var firstRun = Guid.NewGuid();
        var secondRun = Guid.NewGuid();
        var firstConfig = Guid.NewGuid();
        var secondConfig = Guid.NewGuid();
        var stableKey = TfsStableKey.Create(collection, Guid.NewGuid(), 1);
        var firstStory = new TfsStory(stableKey, "First", "Active", null, new Dictionary<string, object?>(), [], [], new HashSet<Guid>());
        var secondStory = new TfsStory(stableKey, "Second", "Active", null, new Dictionary<string, object?>(), [], [], new HashSet<Guid>());

        await store.StartRunAsync(new SyncRunRecord(firstRun, firstConfig, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(snapshotId, firstRun, firstConfig, [firstStory], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));
        await store.StartRunAsync(new SyncRunRecord(secondRun, secondConfig, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(snapshotId, secondRun, secondConfig, [secondStory], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));

        Assert.Equal(2, context.StagingStories.Count());
        Assert.Contains(context.StagingStories, value => value.RunId == firstRun);
        Assert.Contains(context.StagingStories, value => value.RunId == secondRun);
    }

    [Fact]
    public async Task Test_cases_are_historical_only_when_all_linked_stories_are_historical()
    {
        await using var context = TestContextFactory.Create();
        var store = new EfSyncSnapshotStore(context);
        var collection = Guid.NewGuid();
        var project = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var config = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        var historicalStory = TfsStableKey.Create(collection, project, 1);
        var activeStory = TfsStableKey.Create(collection, project, 2);
        var historicalOnlyCase = TfsStableKey.Create(collection, project, 11);
        var sharedCase = TfsStableKey.Create(collection, project, 12);
        var activeOnlyCase = TfsStableKey.Create(collection, project, 13);
        var stories = new[]
        {
            new TfsStory(historicalStory, "Old", "Done", null, new Dictionary<string, object?>(), [], [], new HashSet<Guid>(), IsHistorical: true),
            new TfsStory(activeStory, "Active", "Active", null, new Dictionary<string, object?>(), [], [], new HashSet<Guid>()),
        };
        var links = new[]
        {
            new StoryTestCaseLink(historicalStory, historicalOnlyCase),
            new StoryTestCaseLink(historicalStory, sharedCase),
            new StoryTestCaseLink(activeStory, sharedCase),
            new StoryTestCaseLink(activeStory, activeOnlyCase),
        };

        await store.StartRunAsync(new SyncRunRecord(runId, config, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(snapshotId, runId, config, stories, links, [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));
        await store.PublishAndCompleteAsync(runId, snapshotId, new SyncRunRecord(runId, config, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SyncExecutionStatus.Succeeded, null, new Dictionary<string, int>()));

        var published = await context.PublishedTestCases.ToListAsync();
        Assert.True(Assert.Single(published, value => value.WorkItemId == historicalOnlyCase.WorkItemId).IsHistorical);
        Assert.False(Assert.Single(published, value => value.WorkItemId == sharedCase.WorkItemId).IsHistorical);
        Assert.False(Assert.Single(published, value => value.WorkItemId == activeOnlyCase.WorkItemId).IsHistorical);
    }

    private sealed class ThrowOnceSaveChangesInterceptor : SaveChangesInterceptor
    {
        private int _remaining = 1;

        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData,
            InterceptionResult<int> result)
        {
            if (Interlocked.Exchange(ref _remaining, 0) == 1)
            {
                throw new InvalidOperationException("Simulated persistence failure.");
            }

            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _remaining, 0) == 1)
            {
                return ValueTask.FromException<InterceptionResult<int>>(new InvalidOperationException("Simulated persistence failure."));
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class CountingContextFactory(string database) : IDbContextFactory<TrackingDbContext>
    {
        public int Created { get; private set; }

        public TrackingDbContext CreateDbContext()
        {
            Created++;
            return TestContextFactory.Create(database);
        }

        public Task<TrackingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }
}
