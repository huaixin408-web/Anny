using Microsoft.EntityFrameworkCore;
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

            await store.RestoreAsync(taskId, deleted.RowVersion, Utc(3));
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

        var events = await context.AuditEvents.AsNoTracking().ToListAsync();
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
        Assert.Contains(await context.AuditEvents.ToListAsync(), value => value.Operation == "SoftDelete");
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
}
