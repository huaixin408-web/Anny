using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using TestTracking.Infrastructure.Persistence;

namespace TestTracking.Infrastructure.Tests;

public sealed class TrackingDbContextModelTests
{
    [Fact]
    public void Model_configures_keys_row_versions_filter_lengths_and_tag_uniqueness()
    {
        using var context = TestContextFactory.Create();

        var task = context.Model.FindEntityType(typeof(LocalTaskEntity))!;
        Assert.True(task.FindProperty(nameof(LocalTaskEntity.RowVersion))!.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, task.FindProperty(nameof(LocalTaskEntity.RowVersion))!.ValueGenerated);
        Assert.NotNull(task.GetQueryFilter());
        Assert.Equal(200, task.FindProperty(nameof(LocalTaskEntity.Title))!.GetMaxLength());

        var story = context.Model.FindEntityType(typeof(StoryExtensionEntity))!;
        Assert.Equal(
            [nameof(StoryExtensionEntity.CollectionId), nameof(StoryExtensionEntity.ProjectId), nameof(StoryExtensionEntity.WorkItemId)],
            story.FindPrimaryKey()!.Properties.Select(property => property.Name));
        Assert.True(story.FindProperty(nameof(StoryExtensionEntity.RowVersion))!.IsConcurrencyToken);
        Assert.Equal(2000, story.FindProperty(nameof(StoryExtensionEntity.Notes))!.GetMaxLength());

        var tag = context.Model.FindEntityType(typeof(LocalTaskTagEntity))!;
        Assert.DoesNotContain(tag.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual(
                [nameof(LocalTaskTagEntity.LocalTaskId), nameof(LocalTaskTagEntity.NormalizedName)]));

        var storyTag = context.Model.FindEntityType(typeof(StoryExtensionTagEntity))!;
        Assert.DoesNotContain(storyTag.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual(
                [
                    nameof(StoryExtensionTagEntity.CollectionId),
                    nameof(StoryExtensionTagEntity.ProjectId),
                    nameof(StoryExtensionTagEntity.WorkItemId),
                    nameof(StoryExtensionTagEntity.NormalizedName),
                ]));

        var configuration = context.Model.FindEntityType(typeof(SyncConfigurationEntity))!;
        Assert.Equal(500, configuration.FindProperty(nameof(SyncConfigurationEntity.SecretReference))!.GetMaxLength());
        Assert.Contains(configuration.GetKeys(), key =>
            !ReferenceEquals(key, configuration.FindPrimaryKey()) &&
            key.Properties.Select(property => property.Name).SequenceEqual(
                [nameof(SyncConfigurationEntity.Id), nameof(SyncConfigurationEntity.ConfigVersion)]));

        var scope = context.Model.FindEntityType(typeof(SyncScopeEntity))!;
        var configurationForeignKey = Assert.Single(scope.GetForeignKeys());
        Assert.Equal(
            [nameof(SyncScopeEntity.ConfigurationId), nameof(SyncScopeEntity.ConfigVersion)],
            configurationForeignKey.Properties.Select(property => property.Name));
        Assert.Equal(
            [nameof(SyncConfigurationEntity.Id), nameof(SyncConfigurationEntity.ConfigVersion)],
            configurationForeignKey.PrincipalKey.Properties.Select(property => property.Name));
    }

    [Fact]
    public void Local_task_project_is_optional_for_independent_tasks()
    {
        using var context = TestContextFactory.Create();
        var property = context.Model.FindEntityType(typeof(LocalTaskEntity))!
            .FindProperty(nameof(LocalTaskEntity.ProjectId));

        Assert.NotNull(property);
        Assert.True(property!.IsNullable);
    }

    [Fact]
    public void Tag_factories_trim_and_use_case_insensitive_normalized_keys()
    {
        var taskId = Guid.NewGuid();

        var first = LocalTaskTagEntity.Create(taskId, "  Regression ");
        var second = LocalTaskTagEntity.Create(taskId, "regression");

        Assert.Equal("Regression", first.Name);
        Assert.Equal(first.NormalizedName, second.NormalizedName);
    }

    [Fact]
    public async Task Duplicate_case_insensitive_tag_keys_are_rejected()
    {
        await using var context = TestContextFactory.Create();
        var task = new LocalTaskEntity
        {
            Id = Guid.NewGuid(),
            Title = "Duplicate tags",
            TestOwnerId = "ad-user-1",
            ProjectId = Guid.NewGuid(),
            LastHumanUpdatedAt = DateTimeOffset.UtcNow,
            RowVersion = [1],
        };
        task.Tags.Add(LocalTaskTagEntity.Create(task.Id, "Regression"));
        task.Tags.Add(LocalTaskTagEntity.Create(task.Id, "regression"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            context.LocalTasks.Add(task);
            await context.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Duplicate_case_insensitive_story_tag_keys_are_rejected()
    {
        await using var context = TestContextFactory.Create();
        var story = new StoryExtensionEntity
        {
            CollectionId = Guid.NewGuid(),
            ProjectId = Guid.NewGuid(),
            WorkItemId = 42,
            LastHumanUpdatedAt = DateTimeOffset.UtcNow,
            RowVersion = [1],
        };
        story.Tags.Add(StoryExtensionTagEntity.Create(
            story.CollectionId,
            story.ProjectId,
            story.WorkItemId,
            "Regression"));
        story.Tags.Add(StoryExtensionTagEntity.Create(
            story.CollectionId,
            story.ProjectId,
            story.WorkItemId,
            "regression"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            context.StoryExtensions.Add(story);
            await context.SaveChangesAsync();
        });
    }
}

internal static class TestContextFactory
{
    public static TrackingDbContext Create(
        string? databaseName = null,
        ICurrentActorAccessor? actor = null,
        IRequestContextAccessor? request = null,
        ITimeProvider? time = null)
    {
        var options = new DbContextOptionsBuilder<TrackingDbContext>()
            .UseInMemoryDatabase(databaseName ?? Guid.NewGuid().ToString())
            .Options;

        return new TrackingDbContext(
            options,
            actor ?? new StubActorAccessor(),
            request ?? new StubRequestAccessor(),
            time ?? new StubTimeProvider());
    }
}

internal sealed class StubActorAccessor : ICurrentActorAccessor
{
    public CurrentActor Current { get; init; } = new("ad-user-1", "Ada Lovelace");
}

internal sealed class StubRequestAccessor : IRequestContextAccessor
{
    public string RequestId { get; init; } = "request-1";
}

internal sealed class StubTimeProvider : ITimeProvider
{
    public DateTimeOffset UtcNow { get; init; } = new(2026, 8, 6, 1, 2, 3, TimeSpan.Zero);
}
