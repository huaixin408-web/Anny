using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using TestTracking.Domain;
using TestTracking.Infrastructure.Persistence;

namespace TestTracking.Infrastructure.Tests;

public sealed class PersistenceBehaviorTests
{
    [Fact]
    public async Task Default_list_hides_soft_deleted_tasks_and_admin_can_restore_them()
    {
        var database = Guid.NewGuid().ToString();
        var taskId = Guid.NewGuid();
        await using (var context = TestContextFactory.Create(database))
        {
            context.LocalTasks.Add(CreateTask(taskId, isDeleted: true));
            await context.SaveChangesAsync();
        }

        await using (var context = TestContextFactory.Create(database))
        {
            var store = new LocalTaskStore(context);
            Assert.Empty(await store.ListAsync());
            var deleted = Assert.Single(await store.ListRecycleBinAsync());

            var restoredRowVersion = await store.RestoreAsync(taskId, deleted.RowVersion, Utc(3));
            Assert.Equal(deleted.RowVersion, restoredRowVersion);
        }

        await using (var context = TestContextFactory.Create(database))
        {
            var restored = Assert.Single(await new LocalTaskStore(context).ListAsync());
            Assert.False(restored.IsDeleted);
            Assert.Null(restored.DeletedAt);
        }
    }

    [Fact]
    public async Task Auditing_captures_create_update_soft_delete_restore_and_configuration_without_secrets()
    {
        await using var context = TestContextFactory.Create();
        var task = CreateTask(Guid.NewGuid());
        context.LocalTasks.Add(task);
        await context.SaveChangesAsync();

        task.Title = "Updated title";
        await context.SaveChangesAsync();
        task.IsDeleted = true;
        task.DeletedAt = Utc(2);
        await context.SaveChangesAsync();
        task.IsDeleted = false;
        task.DeletedAt = null;
        await context.SaveChangesAsync();

        const string secret = "vault://must-not-leak";
        var configuration = new SyncConfigurationEntity
        {
            Id = Guid.NewGuid(),
            ConfigVersion = Guid.NewGuid(),
            Name = "TFS sync",
            SecretReference = secret,
            IsActive = true,
        };
        context.SyncConfigurations.Add(configuration);
        await context.SaveChangesAsync();
        configuration.Name = "Renamed TFS sync";
        await context.SaveChangesAsync();

        var events = await context.QueryAuditEvents().ToListAsync();
        Assert.Contains(events, value => value.Operation == "Create" && value.ObjectType == nameof(LocalTaskEntity));
        Assert.Contains(events, value => value.Operation == "Update" && value.BeforeJson!.Contains("Updated title") is false);
        Assert.Contains(events, value => value.Operation == "SoftDelete");
        Assert.Contains(events, value => value.Operation == "Restore");
        Assert.Equal(2, events.Count(value =>
            value.Operation == "ConfigurationChange" &&
            value.ObjectType == nameof(SyncConfigurationEntity)));
        Assert.All(events, value =>
        {
            Assert.DoesNotContain(secret, value.BeforeJson ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, value.AfterJson ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("SecretReference", value.BeforeJson ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("SecretReference", value.AfterJson ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain("RowVersion", value.AfterJson ?? string.Empty, StringComparison.Ordinal);
        });
        Assert.All(events, value => Assert.Equal("request-1", value.RequestId));
        Assert.All(events, value => Assert.Equal("ad-user-1", value.ActorImmutableId));
        Assert.All(events, value => Assert.Equal(Utc(1).AddMinutes(2).AddSeconds(3), value.OccurredAt));
        Assert.DoesNotContain(events, value => value.ObjectType == nameof(AuditEventEntity));
    }

    [Fact]
    public void Direct_audit_add_is_rejected_before_save_processing()
    {
        using var context = TestContextFactory.Create();
        context.Add(CreateAudit());

        var exception = Assert.Throws<InvalidOperationException>(() => context.SaveChanges());

        Assert.Contains("append-only", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Direct_audit_modify_is_rejected_before_save_processing()
    {
        using var context = TestContextFactory.Create();
        var audit = CreateAudit();
        context.Entry(audit).State = EntityState.Modified;

        var exception = Assert.Throws<InvalidOperationException>(() => context.SaveChanges());

        Assert.Contains("append-only", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Direct_audit_delete_is_rejected_before_save_processing()
    {
        using var context = TestContextFactory.Create();
        var audit = CreateAudit();
        context.Entry(audit).State = EntityState.Deleted;

        var exception = Assert.Throws<InvalidOperationException>(() => context.SaveChanges());

        Assert.Contains("append-only", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Audit_construction_failure_does_not_leave_partial_added_events_tracked()
    {
        var options = new DbContextOptionsBuilder<TrackingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var context = new TrackingDbContext(
            options,
            new ThrowingActorAccessor(),
            new StubRequestAccessor(),
            new StubTimeProvider());
        context.Projects.Add(new ProjectEntity { ProjectId = Guid.NewGuid(), Name = "Project" });
        context.TrackedUsers.Add(new TrackedUserEntity
        {
            ImmutableId = "audit-test-user",
            DisplayName = "Audit Test",
            Email = "audit-test@example.test",
        });

        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        Assert.DoesNotContain(
            context.ChangeTracker.Entries<AuditEventEntity>(),
            entry => entry.State == EntityState.Added);
    }

    [Fact]
    public async Task Cancelled_save_detaches_attempt_audits_so_retry_does_not_duplicate_them()
    {
        await using var context = TestContextFactory.Create();
        context.LocalTasks.Add(CreateTask(Guid.NewGuid()));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.SaveChangesAsync(cancellation.Token));
        Assert.DoesNotContain(
            context.ChangeTracker.Entries<AuditEventEntity>(),
            entry => entry.State == EntityState.Added);

        await context.SaveChangesAsync();
        Assert.Single(await context.QueryAuditEvents().ToListAsync());
    }

    [Fact]
    public void Failed_sync_save_detaches_attempt_audits_so_retry_does_not_duplicate_them()
    {
        var options = new DbContextOptionsBuilder<TrackingDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new ThrowOnceSaveChangesInterceptor())
            .Options;
        using var context = new TrackingDbContext(
            options,
            new StubActorAccessor(),
            new StubRequestAccessor(),
            new StubTimeProvider());
        context.LocalTasks.Add(CreateTask(Guid.NewGuid()));

        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        Assert.DoesNotContain(
            context.ChangeTracker.Entries<AuditEventEntity>(),
            entry => entry.State == EntityState.Added);

        context.SaveChanges();
        Assert.Single(context.QueryAuditEvents().ToList());
    }

    [Fact]
    public async Task Local_task_update_copies_only_business_fields_and_never_regresses_lifecycle_values()
    {
        await using var context = TestContextFactory.Create();
        var task = CreateTask(Guid.NewGuid());
        context.LocalTasks.Add(task);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var requested = CreateTask(task.Id, projectId: task.ProjectId);
        requested.Title = "Business update";
        requested.IsDeleted = true;
        requested.DeletedAt = Utc(9);
        requested.LastHumanUpdatedAt = Utc(0);
        requested.RowVersion = [99];

        var newRowVersion = await new LocalTaskStore(context).UpdateAsync(requested, [1]);

        var persisted = await context.LocalTasks
            .IgnoreQueryFilters()
            .SingleAsync(value => value.Id == task.Id);
        Assert.Equal("Business update", persisted.Title);
        Assert.False(persisted.IsDeleted);
        Assert.Null(persisted.DeletedAt);
        Assert.Equal(Utc(1), persisted.LastHumanUpdatedAt);
        Assert.Equal([1], newRowVersion);
    }

    [Fact]
    public async Task Direct_tag_changes_require_a_tracked_owner_and_audit_parent_touch()
    {
        await using var context = TestContextFactory.Create();
        var task = CreateTask(Guid.NewGuid());
        context.LocalTasks.Add(task);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var tracked = await context.LocalTasks.Include(value => value.Tags).SingleAsync();
        tracked.Tags.Add(LocalTaskTagEntity.Create(task.Id, "Tracked"));
        await context.SaveChangesAsync();

        Assert.Contains(
            await context.QueryAuditEvents().ToListAsync(),
            value => value.ObjectType == nameof(LocalTaskEntity) && value.Operation == "Update");
    }

    [Fact]
    public async Task Store_translates_stale_row_version_to_clear_concurrency_exception()
    {
        await using var context = TestContextFactory.Create();
        var task = CreateTask(Guid.NewGuid());
        task.RowVersion = [1];
        context.LocalTasks.Add(task);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var store = new LocalTaskStore(context);
        var exception = await Assert.ThrowsAsync<PersistenceConcurrencyException>(() =>
            store.SoftDeleteAsync(task.Id, [9], Utc(2)));

        Assert.Contains("changed by another user", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Direct_remove_soft_deletes_task_preserves_tags_and_audits_soft_delete()
    {
        await using var context = TestContextFactory.Create();
        var task = CreateTask(Guid.NewGuid());
        task.Tags.Add(LocalTaskTagEntity.Create(task.Id, "Regression"));
        context.LocalTasks.Add(task);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var persisted = await context.LocalTasks.Include(value => value.Tags).SingleAsync();
        context.LocalTasks.Remove(persisted);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        Assert.Empty(await context.LocalTasks.ToListAsync());
        var deleted = await context.LocalTasks
            .IgnoreQueryFilters()
            .Include(value => value.Tags)
            .SingleAsync();
        Assert.True(deleted.IsDeleted);
        Assert.Equal(Utc(1).AddMinutes(2).AddSeconds(3), deleted.DeletedAt);
        Assert.Single(deleted.Tags);
        Assert.Contains(await context.QueryAuditEvents().ToListAsync(), value => value.Operation == "SoftDelete");
    }

    [Fact]
    public async Task Local_task_tag_only_update_still_checks_parent_row_version()
    {
        await using var context = TestContextFactory.Create();
        var task = CreateTask(Guid.NewGuid());
        context.LocalTasks.Add(task);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var detached = CreateTask(task.Id, projectId: task.ProjectId);
        detached.Tags.Add(LocalTaskTagEntity.Create(task.Id, "NewTag"));

        await Assert.ThrowsAsync<PersistenceConcurrencyException>(() =>
            new LocalTaskStore(context).UpdateAsync(detached, [9]));
    }

    [Fact]
    public async Task Local_task_no_op_update_still_checks_parent_row_version()
    {
        await using var context = TestContextFactory.Create();
        var task = CreateTask(Guid.NewGuid());
        context.LocalTasks.Add(task);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var unchanged = CreateTask(task.Id, projectId: task.ProjectId);
        unchanged.LastHumanUpdatedAt = default;

        await Assert.ThrowsAsync<PersistenceConcurrencyException>(() =>
            new LocalTaskStore(context).UpdateAsync(unchanged, [9]));
    }

    [Fact]
    public async Task Story_extension_scalar_update_translates_stale_row_version()
    {
        await using var context = TestContextFactory.Create();
        var story = CreateStory();
        context.StoryExtensions.Add(story);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var detached = CreateStory(story.CollectionId, story.ProjectId, story.WorkItemId);
        detached.Notes = "Changed";

        await Assert.ThrowsAsync<PersistenceConcurrencyException>(() =>
            new StoryExtensionStore(context).UpdateAsync(detached, [9]));
    }

    [Fact]
    public async Task Story_extension_tag_only_update_still_checks_parent_row_version()
    {
        await using var context = TestContextFactory.Create();
        var story = CreateStory();
        context.StoryExtensions.Add(story);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var detached = CreateStory(story.CollectionId, story.ProjectId, story.WorkItemId);
        detached.Tags.Add(StoryExtensionTagEntity.Create(
            story.CollectionId,
            story.ProjectId,
            story.WorkItemId,
            "NewTag"));

        await Assert.ThrowsAsync<PersistenceConcurrencyException>(() =>
            new StoryExtensionStore(context).UpdateAsync(detached, [9]));
    }

    [Fact]
    public async Task Story_extension_no_op_update_still_checks_parent_row_version()
    {
        await using var context = TestContextFactory.Create();
        var story = CreateStory();
        context.StoryExtensions.Add(story);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var unchanged = CreateStory(story.CollectionId, story.ProjectId, story.WorkItemId);
        unchanged.LastHumanUpdatedAt = default;

        await Assert.ThrowsAsync<PersistenceConcurrencyException>(() =>
            new StoryExtensionStore(context).UpdateAsync(unchanged, [9]));
    }

    private static LocalTaskEntity CreateTask(
        Guid id,
        bool isDeleted = false,
        Guid? projectId = null) => new()
    {
        Id = id,
        Title = "Run regression suite",
        TestOwnerId = "ad-user-1",
        Status = WorkStatus.NotStarted,
        ProjectId = projectId ?? Guid.NewGuid(),
        LastHumanUpdatedAt = Utc(1),
        IsDeleted = isDeleted,
        DeletedAt = isDeleted ? Utc(2) : null,
        RowVersion = [1],
    };

    private static StoryExtensionEntity CreateStory(
        Guid? collectionId = null,
        Guid? projectId = null,
        int workItemId = 42) => new()
    {
        CollectionId = collectionId ?? Guid.NewGuid(),
        ProjectId = projectId ?? Guid.NewGuid(),
        WorkItemId = workItemId,
        TestOwnerId = "ad-user-1",
        LastHumanUpdatedAt = Utc(1),
        RowVersion = [1],
    };

    private static DateTimeOffset Utc(int hour) => new(2026, 8, 6, hour, 0, 0, TimeSpan.Zero);

    private static AuditEventEntity CreateAudit() => new()
    {
        ObjectType = nameof(ProjectEntity),
        ObjectId = Guid.NewGuid().ToString(),
        Operation = "Create",
        ActorImmutableId = "audit-test-user",
        ActorDisplayName = "Audit Test",
        OccurredAt = Utc(1),
        RequestId = "audit-test-request",
    };

    private sealed class ThrowOnceSaveChangesInterceptor : SaveChangesInterceptor
    {
        private bool _throw = true;

        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData,
            InterceptionResult<int> result)
        {
            if (_throw)
            {
                _throw = false;
                throw new InvalidOperationException("Simulated persistence failure.");
            }

            return result;
        }
    }

    private sealed class ThrowingActorAccessor : ICurrentActorAccessor
    {
        private int _reads;

        public CurrentActor Current
        {
            get
            {
                if (++_reads >= 3)
                {
                    throw new InvalidOperationException("Simulated audit construction failure.");
                }

                return new CurrentActor("audit-test-user", "Audit Test");
            }
        }
    }
}
