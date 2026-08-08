using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using TestTracking.Domain;
using TestTracking.Infrastructure.Persistence;
using TestTracking.Tfs;

namespace TestTracking.SqlServerIntegrationTests;

public sealed class SqlServerPersistenceIntegrationTests
{
    [SqlServerFact]
    public async Task Tfs_publish_rotates_current_and_previous_snapshots()
    {
        await using var context = await SqlServerTestContext.CreateMigratedAsync();
        var store = new EfSyncSnapshotStore(context);

        for (var index = 0; index < 3; index++)
        {
            var runId = Guid.NewGuid();
            var configVersion = Guid.NewGuid();
            var snapshotId = Guid.NewGuid();
            await store.StartRunAsync(new SyncRunRecord(runId, configVersion, DateTimeOffset.UtcNow, null, SyncExecutionStatus.Running, null, new Dictionary<string, int>()));
            await store.StageAsync(new SyncStagingData(snapshotId, runId, configVersion, [], [], [], new Dictionary<TfsStableKey, TestCaseSummary>(), new HashSet<int>()));
            await store.PublishAndCompleteAsync(runId, snapshotId, new SyncRunRecord(runId, configVersion, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SyncExecutionStatus.Succeeded, null, new Dictionary<string, int>()));
        }

        Assert.Equal(2, await context.PublishedSnapshots.CountAsync());
        Assert.Equal(3, await context.SyncRuns.CountAsync(value => value.Status == SyncRunStatus.Succeeded));
    }

    [SqlServerFact]
    public async Task Sql_app_lock_contention_returns_skipped_second_lease()
    {
        var connectionString = Environment.GetEnvironmentVariable("TESTTRACKING_SQLSERVER_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return;
        }

        await using var migrated = await SqlServerTestContext.CreateMigratedAsync();

        var options = new DbContextOptionsBuilder<TrackingDbContext>()
            .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(TrackingDbContext).Assembly.GetName().Name))
            .Options;
        var provider = new SqlServerSyncLeaseProvider(new SqlContextFactory(options));
        var configurationId = Guid.NewGuid();
        await using var first = await provider.AcquireAsync(configurationId);
        Assert.True(first.Acquired);
        await using var second = await provider.AcquireAsync(configurationId);
        Assert.False(second.Acquired);
    }

    [SqlServerFact]
    public async Task Migration_applies_and_database_is_reachable()
    {
        await using var context = await SqlServerTestContext.CreateMigratedAsync();

        Assert.True(await context.Database.CanConnectAsync());
        Assert.Contains(
            "20260806000000_InitialPersistence",
            await context.Database.GetAppliedMigrationsAsync());
    }

    [SqlServerFact]
    public async Task Tag_only_changes_use_parent_row_version_for_two_context_concurrency()
    {
        await using var first = await SqlServerTestContext.CreateMigratedAsync();
        await using var second = await SqlServerTestContext.CreateMigratedAsync();
        var taskId = Guid.NewGuid();
        first.LocalTasks.Add(CreateTask(taskId));
        await first.SaveChangesAsync();
        first.ChangeTracker.Clear();
        second.ChangeTracker.Clear();

        var firstTask = await first.LocalTasks.Include(value => value.Tags).SingleAsync(value => value.Id == taskId);
        var secondTask = await second.LocalTasks.Include(value => value.Tags).SingleAsync(value => value.Id == taskId);
        firstTask.Tags.Add(LocalTaskTagEntity.Create(taskId, "first"));
        await first.SaveChangesAsync();

        secondTask.Tags.Add(LocalTaskTagEntity.Create(taskId, "second"));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [SqlServerFact]
    public async Task Story_tag_only_changes_use_parent_row_version_for_two_context_concurrency()
    {
        await using var first = await SqlServerTestContext.CreateMigratedAsync();
        await using var second = await SqlServerTestContext.CreateMigratedAsync();
        var story = CreateStory();
        first.StoryExtensions.Add(story);
        await first.SaveChangesAsync();
        first.ChangeTracker.Clear();
        second.ChangeTracker.Clear();

        var firstStory = await first.StoryExtensions
            .Include(value => value.Tags)
            .SingleAsync(value => value.CollectionId == story.CollectionId && value.ProjectId == story.ProjectId);
        var secondStory = await second.StoryExtensions
            .Include(value => value.Tags)
            .SingleAsync(value => value.CollectionId == story.CollectionId && value.ProjectId == story.ProjectId);
        firstStory.Tags.Add(StoryExtensionTagEntity.Create(
            story.CollectionId,
            story.ProjectId,
            story.WorkItemId,
            "first"));
        await first.SaveChangesAsync();

        secondStory.Tags.Add(StoryExtensionTagEntity.Create(
            story.CollectionId,
            story.ProjectId,
            story.WorkItemId,
            "second"));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [SqlServerFact]
    public async Task Tag_foreign_key_rejects_an_orphan_row()
    {
        await using var context = await SqlServerTestContext.CreateMigratedAsync();
        await Assert.ThrowsAnyAsync<DbException>(() => context.Database.ExecuteSqlRawAsync(
            "INSERT INTO [LocalTaskTags] ([LocalTaskId], [NormalizedName], [Name]) VALUES ({0}, {1}, {2})",
            Guid.NewGuid(),
            "ORPHAN",
            "Orphan"));
    }

    [SqlServerFact]
    public async Task Soft_delete_inside_transaction_rolls_back_cleanly()
    {
        await using var context = await SqlServerTestContext.CreateMigratedAsync();
        var task = CreateTask(Guid.NewGuid());
        context.LocalTasks.Add(task);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var persisted = await context.LocalTasks.SingleAsync(value => value.Id == task.Id);
        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await new LocalTaskStore(context).SoftDeleteAsync(
                persisted.Id,
                persisted.RowVersion,
                DateTimeOffset.UtcNow);
            await transaction.RollbackAsync();
        }

        await using var verification = await SqlServerTestContext.CreateMigratedAsync();
        Assert.Single(await new LocalTaskStore(verification).ListAsync());
    }

    private static LocalTaskEntity CreateTask(Guid id) => new()
    {
        Id = id,
        Title = "SQL Server integration",
        TestOwnerId = "integration-test",
        Status = WorkStatus.NotStarted,
        ProjectId = Guid.NewGuid(),
        LastHumanUpdatedAt = DateTimeOffset.UtcNow,
    };

    private static StoryExtensionEntity CreateStory() => new()
    {
        CollectionId = Guid.NewGuid(),
        ProjectId = Guid.NewGuid(),
        WorkItemId = Random.Shared.Next(1, int.MaxValue),
        TestOwnerId = "integration-test",
        LastHumanUpdatedAt = DateTimeOffset.UtcNow,
    };
}

internal static class SqlServerTestContext
{
    public const string SkipReason =
        "SKIP: TESTTRACKING_SQLSERVER_CONNECTION is not set; SQL Server integration tests require an explicit database.";

    public static async Task<TrackingDbContext> CreateMigratedAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("TESTTRACKING_SQLSERVER_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(SkipReason);
        }

        var options = new DbContextOptionsBuilder<TrackingDbContext>()
            .UseSqlServer(connectionString, sql => sql.MigrationsAssembly(typeof(TrackingDbContext).Assembly.GetName().Name))
            .Options;
        var context = new TrackingDbContext(
            options,
            new IntegrationActorAccessor(),
            new IntegrationRequestContextAccessor(),
            new IntegrationTimeProvider());
        await context.Database.MigrateAsync();
        return context;
    }
}

internal sealed class SqlContextFactory(DbContextOptions<TrackingDbContext> options) : IDbContextFactory<TrackingDbContext>
{
    public TrackingDbContext CreateDbContext() => new(
        options,
        new IntegrationActorAccessor(),
        new IntegrationRequestContextAccessor(),
        new IntegrationTimeProvider());

    public Task<TrackingDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());
}

internal sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TESTTRACKING_SQLSERVER_CONNECTION")))
        {
            Skip = SqlServerTestContext.SkipReason;
        }
    }
}

internal sealed class IntegrationActorAccessor : ICurrentActorAccessor
{
    public CurrentActor Current => new("sqlserver-integration", "SQL Server integration");
}

internal sealed class IntegrationRequestContextAccessor : IRequestContextAccessor
{
    public string RequestId => "sqlserver-integration";
}

internal sealed class IntegrationTimeProvider : ITimeProvider
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
