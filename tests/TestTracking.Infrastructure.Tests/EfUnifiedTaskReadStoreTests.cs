using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TestTracking.Application.Queries;
using TestTracking.Domain;
using TestTracking.Infrastructure.Persistence;
using TestTracking.Infrastructure.Queries;

namespace TestTracking.Infrastructure.Tests;

public sealed class EfUnifiedTaskReadStoreTests
{
    [Fact]
    public async Task Read_merges_local_current_snapshot_extensions_and_effective_state_mapping()
    {
        var database = Guid.NewGuid().ToString();
        var collection = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var configVersion = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();
        var activeStoryId = 101;
        var unmappedStoryId = 102;
        var historicalStoryId = 103;

        await using (var context = CreateContext(database))
        {
            context.Projects.Add(new ProjectEntity { ProjectId = projectId, Name = "Project One", IsActive = true });
            context.TrackedUsers.AddRange(
                new TrackedUserEntity { ImmutableId = "owner-1", DisplayName = "Owner One", Email = "owner1@example.test", IsActive = true },
                new TrackedUserEntity { ImmutableId = "owner-inactive", DisplayName = "Former Owner", Email = "former@example.test", IsActive = false });

            var local = new LocalTaskEntity
            {
                Id = Guid.NewGuid(),
                Title = "Local task",
                TestOwnerId = "owner-1",
                ProjectId = projectId,
                Status = WorkStatus.InProgress,
                LastHumanUpdatedAt = DateTimeOffset.UtcNow,
                RowVersion = [3],
            };
            local.Tags.Add(LocalTaskTagEntity.Create(local.Id, "local-tag"));
            context.LocalTasks.Add(local);

            context.PublishedSnapshots.Add(new PublishedSnapshotEntity
            {
                SnapshotId = snapshotId,
                RunId = Guid.NewGuid(),
                ConfigVersion = configVersion,
                PublishedAt = DateTimeOffset.UtcNow,
                IsCurrent = true,
                ConfiguredPlanIdsJson = "[]",
            });
            context.StateMappings.Add(new StateMappingEntity
            {
                Id = Guid.NewGuid(),
                ConfigurationId = Guid.NewGuid(),
                ConfigVersion = configVersion,
                TfsState = "Active",
                WorkStatus = WorkStatus.InProgress,
            });
            context.PublishedStories.AddRange(
                NewStory(snapshotId, collection, projectId, activeStoryId, "Active", isHistorical: false),
                NewStory(snapshotId, collection, projectId, unmappedStoryId, "Unknown", isHistorical: false),
                NewStory(snapshotId, collection, projectId, historicalStoryId, "Active", isHistorical: true));

            var extension = new StoryExtensionEntity
            {
                CollectionId = collection,
                ProjectId = projectId,
                WorkItemId = activeStoryId,
                TestOwnerId = "owner-inactive",
                Notes = "extension note",
                LastHumanUpdatedAt = DateTimeOffset.UtcNow,
                RowVersion = [7],
            };
            extension.Tags.Add(StoryExtensionTagEntity.Create(collection, projectId, activeStoryId, "story-tag"));
            context.StoryExtensions.Add(extension);
            await context.SaveChangesAsync();
        }

        var store = new EfUnifiedTaskReadStore(new TestContextFactory(database));
        var rows = await store.ReadAsync();

        Assert.Equal(4, rows.Count);
        var localRow = Assert.Single(rows, row => row.Source == TaskSource.Local);
        Assert.Equal("local-tag", Assert.Single(localRow.Tags));
        Assert.Equal(new byte[] { 3 }, localRow.RowVersion);

        var mapped = Assert.Single(rows, row => row.StableId.EndsWith($":{activeStoryId}", StringComparison.Ordinal));
        Assert.Equal(WorkStatus.InProgress, mapped.Status);
        Assert.Equal("owner-inactive", mapped.TestOwnerId);
        Assert.False(mapped.TestOwnerIsActive);
        Assert.Equal("extension note", mapped.Notes);
        Assert.Equal("story-tag", Assert.Single(mapped.Tags));
        Assert.Equal(new byte[] { 7 }, mapped.RowVersion);

        var unmapped = Assert.Single(rows, row => row.StableId.EndsWith($":{unmappedStoryId}", StringComparison.Ordinal));
        Assert.Null(unmapped.Status);
        Assert.True(unmapped.IsStateUnmapped);
        Assert.Empty(unmapped.RowVersion);

        var historical = Assert.Single(rows, row => row.StableId.EndsWith($":{historicalStoryId}", StringComparison.Ordinal));
        Assert.True(historical.IsHistorical);
    }

    private static PublishedStoryEntity NewStory(
        Guid snapshotId,
        Guid collectionId,
        Guid projectId,
        int workItemId,
        string state,
        bool isHistorical) => new()
        {
            SnapshotId = snapshotId,
            RunId = Guid.NewGuid(),
            CollectionId = collectionId,
            ProjectId = projectId,
            WorkItemId = workItemId,
            Title = $"Story {workItemId}",
            State = state,
            IsHistorical = isHistorical,
            ChangedDate = DateTimeOffset.UtcNow,
            FieldsJson = "{}",
            ScopeIdsJson = "[]",
            RelationsJson = "[]",
        };

    private static TrackingDbContext CreateContext(string database) => new(
        new DbContextOptionsBuilder<TrackingDbContext>().UseInMemoryDatabase(database).Options,
        new StubActorAccessor(),
        new StubRequestAccessor(),
        new StubTimeProvider());

    private sealed class TestContextFactory : IDbContextFactory<TrackingDbContext>
    {
        private readonly string _database;

        public TestContextFactory(string database) => _database = database;

        public TrackingDbContext CreateDbContext() => CreateContext(_database);

        public Task<TrackingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateContext(_database));
    }
}
