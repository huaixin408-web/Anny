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

    private static TfsSyncConfiguration Configuration() => new(
        Guid.NewGuid(),
        [new TfsScope(Guid.NewGuid(), Guid.NewGuid(), "Area", "Iteration")],
        []);

    private sealed class FakeReadClient : ITfsReadClient
    {
        public bool ThrowOnQuery { get; init; }
        public Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default) => Task.FromResult(new TfsCapabilities(true, "2022", true, true, true, true, []));
        public Task<IReadOnlyList<TfsStory>> QueryStories(IReadOnlyCollection<TfsScope> scopes, CancellationToken cancellationToken = default)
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
}
