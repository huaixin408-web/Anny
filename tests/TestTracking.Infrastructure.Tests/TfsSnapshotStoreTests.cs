using TestTracking.Domain;
using TestTracking.Infrastructure.Persistence;
using TestTracking.Tfs;

namespace TestTracking.Infrastructure.Tests;

public sealed class TfsSnapshotStoreTests
{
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
}
