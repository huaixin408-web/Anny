using System.Net;
using System.Net.Http.Json;
using TestTracking.Domain;
using TestTracking.Tfs;

namespace TestTracking.Tfs.Tests;

public sealed class SyncSemanticsTests
{
    [Fact]
    public async Task Three_publications_keep_only_current_and_previous_and_allow_empty()
    {
        var store = new InMemorySyncSnapshotStore();
        var runs = new List<Guid>();
        for (var index = 0; index < 3; index++)
        {
            var run = Guid.NewGuid();
            var config = Guid.NewGuid();
            runs.Add(run);
            await store.StartRunAsync(new SyncRunRecord(run, config, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
            await store.StageAsync(new SyncStagingData(Guid.NewGuid(), run, config, Array.Empty<TfsStory>(), Array.Empty<StoryTestCaseLink>(), Array.Empty<TfsTestResult>(), new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));
            await store.PublishAndCompleteAsync(run, store.Staging.Single().SnapshotId, new SyncRunRecord(run, Guid.Empty, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SyncExecutionStatus.Succeeded, null, new Dictionary<string, int>()));
        }

        Assert.NotNull(await store.GetCurrentAsync());
        Assert.NotNull(await store.GetPreviousAsync());
        Assert.Equal(3, store.Runs.Count(value => value.Status == SyncExecutionStatus.Succeeded));
        Assert.Equal(2, store.PublishedSnapshots.Count);
        Assert.Empty(store.Staging);
    }

    [Fact]
    public async Task In_memory_publish_requires_the_staged_snapshot_and_rejects_replay()
    {
        var store = new InMemorySyncSnapshotStore();
        var run = Guid.NewGuid();
        var config = Guid.NewGuid();
        var snapshot = Guid.NewGuid();
        await store.StartRunAsync(new SyncRunRecord(run, config, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(snapshot, run, config, [], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PublishAsync(run, Guid.NewGuid()));
        await store.PublishAndCompleteAsync(run, snapshot, new SyncRunRecord(run, config, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SyncExecutionStatus.Succeeded, null, new Dictionary<string, int>()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.PublishAsync(run, snapshot));
    }

    [Fact]
    public async Task Cleanup_removes_ended_run_staging_after_24_hours_but_not_before()
    {
        var store = new InMemorySyncSnapshotStore();
        var run = Guid.NewGuid();
        var config = Guid.NewGuid();
        var attempted = DateTimeOffset.UtcNow.AddDays(-2);
        await store.StartRunAsync(new SyncRunRecord(run, config, attempted, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(Guid.NewGuid(), run, config, Array.Empty<TfsStory>(), Array.Empty<StoryTestCaseLink>(), Array.Empty<TfsTestResult>(), new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));
        await store.CompleteRunAsync(new SyncRunRecord(run, Guid.NewGuid(), attempted, attempted, SyncExecutionStatus.Failed, "SYNC_HTTP", new Dictionary<string, int>()));

        await store.CleanupAsync(attempted.AddHours(23));
        Assert.Single(store.Staging);
        await store.CleanupAsync(attempted.AddHours(25));
        Assert.Empty(store.Staging);
    }

    [Fact]
    public async Task Cleanup_removes_abandoned_running_run_staging_after_180_days()
    {
        var store = new InMemorySyncSnapshotStore();
        var run = Guid.NewGuid();
        var config = Guid.NewGuid();
        var attempted = DateTimeOffset.UtcNow.AddDays(-181);
        await store.StartRunAsync(new SyncRunRecord(run, config, attempted, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
        await store.StageAsync(new SyncStagingData(Guid.NewGuid(), run, config, [], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));

        await store.CleanupAsync(DateTimeOffset.UtcNow);

        Assert.Empty(store.Runs);
        Assert.Empty(store.Staging);
    }

    [Fact]
    public async Task Lease_contention_is_skipped_and_acquire_errors_are_failed()
    {
        var configuration = new TfsSyncConfiguration(Guid.NewGuid(), [], []);
        var client = new MinimalClient();
        var skipped = new SyncCoordinator(client, new FixedLeaseProvider(false), new InMemorySyncSnapshotStore());
        var skippedResult = await skipped.RunAsync(configuration);
        Assert.Equal(SyncExecutionStatus.Skipped, skippedResult.Status);

        var failedStore = new InMemorySyncSnapshotStore();
        var failed = new SyncCoordinator(client, new ThrowingLeaseProvider(), failedStore);
        var failedResult = await failed.RunAsync(configuration);
        Assert.Equal(SyncExecutionStatus.Failed, failedResult.Status);
        Assert.Equal(SyncExecutionStatus.Failed, Assert.Single(failedStore.Runs).Status);
    }

    [Fact]
    public async Task Capability_404_and_unsupported_versions_never_enable_sync()
    {
        var handler = new DelegateHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("connectionData", StringComparison.OrdinalIgnoreCase))
            {
                return Json(new { serverVersion = "2017.0" });
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(handler);
        var client = new TfsReadClient(http, new TfsConnectionOptions("https://tfs.local", "collection", "project", null));

        var capabilities = await client.ProbeCapabilities();

        Assert.False(capabilities.IsSupported);
        Assert.Contains("server-version", capabilities.MissingItems);
        Assert.Contains("test-plans", capabilities.MissingItems);
    }

    private sealed class MinimalClient : ITfsReadClient
    {
        public Task<TfsCapabilities> ProbeCapabilities(CancellationToken cancellationToken = default) => Task.FromResult(new TfsCapabilities(true, "Azure DevOps Server 2022", true, true, true, true, []));
        public Task<IReadOnlyList<TfsStory>> QueryStories(IReadOnlyCollection<TfsScope> scopes, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsStory>>([]);
        public Task<IReadOnlyList<TfsStoryRevision>> GetStoryRevisions(TfsStableKey storyKey, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsStoryRevision>>([]);
        public Task<IReadOnlyList<TfsWorkItemLink>> GetLinkedTestCases(IReadOnlyCollection<TfsStableKey> storyKeys, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsWorkItemLink>>([]);
        public Task<IReadOnlyList<TfsTestResult>> GetTestResults(TfsTestPlanSelection plan, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TfsTestResult>>([]);
        public Task<TfsIterationDates?> GetIterationDates(TfsScope scope, CancellationToken cancellationToken = default) => Task.FromResult<TfsIterationDates?>(null);
    }

    private sealed class FixedLeaseProvider(bool acquired) : ISyncLeaseProvider
    {
        public Task<ISyncLease> AcquireAsync(Guid configurationId, CancellationToken cancellationToken = default) => Task.FromResult<ISyncLease>(new FixedLease(acquired));
    }

    private sealed class ThrowingLeaseProvider : ISyncLeaseProvider
    {
        public Task<ISyncLease> AcquireAsync(Guid configurationId, CancellationToken cancellationToken = default) => throw new InvalidOperationException("connection failed");
    }

    private sealed class FixedLease(bool acquired) : ISyncLease
    {
        public bool Acquired => acquired;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> callback) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(callback(request));
    }

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
}
