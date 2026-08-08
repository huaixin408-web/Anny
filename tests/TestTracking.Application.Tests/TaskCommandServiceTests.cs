using TestTracking.Application.Commands;
using TestTracking.Domain;

namespace TestTracking.Application.Tests;

public sealed class TaskCommandServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 6, 10, 0, 0, TimeSpan.FromHours(8));
    private static readonly Guid Project = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public async Task Create_and_update_require_matching_base64_row_version()
    {
        var store = new InMemoryLocalTaskAggregateStore();
        var service = new LocalTaskCommandService(store, defaultProjectId: Project, clock: () => Now);
        var created = await service.CreateAsync(new CreateLocalTaskRequest("Task", "u1", Project, Now: Now));

        var updated = await service.UpdateAsync(created.Task.Id, new UpdateLocalTaskRequest(
            Convert.ToBase64String(created.RowVersion), Title: "Renamed", Now: Now.AddMinutes(1)));

        Assert.Equal("Renamed", updated.Task.Title);
        await Assert.ThrowsAsync<ApplicationConcurrencyException>(() => service.UpdateAsync(
            created.Task.Id,
            new UpdateLocalTaskRequest(Convert.ToBase64String(created.RowVersion), Title: "Stale", Now: Now.AddMinutes(2))));
    }

    [Fact]
    public async Task Inactive_owner_is_rejected_for_new_local_task()
    {
        var users = new InMemoryUserDirectory([("u1", "Inactive", false)]);
        var service = new LocalTaskCommandService(new InMemoryLocalTaskAggregateStore(), users, defaultProjectId: Project, clock: () => Now);

        await Assert.ThrowsAsync<InvalidCommandException>(() => service.CreateAsync(new CreateLocalTaskRequest("Task", "u1", Project, Now: Now)));
    }

    [Fact]
    public async Task Independent_local_task_may_omit_project()
    {
        var service = new LocalTaskCommandService(new InMemoryLocalTaskAggregateStore(), clock: () => Now);

        var result = await service.CreateAsync(new CreateLocalTaskRequest("Independent", "u1", null, Now: Now));

        Assert.Null(result.Task.ProjectId);
    }

    [Fact]
    public async Task Linking_an_independent_task_inherits_the_story_project()
    {
        var store = new InMemoryLocalTaskAggregateStore();
        var service = new LocalTaskCommandService(store, clock: () => Now);
        var created = await service.CreateAsync(new CreateLocalTaskRequest("Independent", "u1", null, Now: Now));
        var story = TfsStableKey.Create(Guid.NewGuid(), Project, 42);

        var updated = await service.UpdateAsync(created.Task.Id, new UpdateLocalTaskRequest(
            Convert.ToBase64String(created.RowVersion), LinkedStory: story, Now: Now.AddMinutes(1)));

        Assert.Equal(Project, updated.Task.ProjectId);
        Assert.Equal(story, updated.Task.LinkedStoryKey);
    }

    [Fact]
    public async Task A_linked_story_rejects_an_explicit_project_mismatch()
    {
        var story = TfsStableKey.Create(Guid.NewGuid(), Project, 42);
        var service = new LocalTaskCommandService(new InMemoryLocalTaskAggregateStore(), clock: () => Now);

        await Assert.ThrowsAsync<InvalidCommandException>(() => service.CreateAsync(new CreateLocalTaskRequest(
            "Linked", "u1", Guid.NewGuid(), Now: Now, LinkedStory: story)));
    }

    [Fact]
    public async Task Story_extension_reuses_tag_and_notes_validation()
    {
        var key = new StoryExtensionKey(Guid.NewGuid(), Guid.NewGuid(), 10);
        var store = new InMemoryStoryExtensionStore();
        var added = new StoryExtensionState(key, null, [], null, Now, []);
        var rowVersion = await store.AddAsync(added);
        var service = new StoryExtensionCommandService(store, clock: () => Now);

        await Assert.ThrowsAsync<InvalidCommandException>(() => service.UpdateAsync(
            key,
            new UpdateStoryExtensionRequest(Convert.ToBase64String(rowVersion), null, [new string('x', 51)], null, Now)));
    }

    [Fact]
    public async Task Story_extension_upserts_without_token_then_requires_token_for_updates()
    {
        var key = new StoryExtensionKey(Guid.NewGuid(), Project, 10);
        var store = new InMemoryStoryExtensionStore();
        var service = new StoryExtensionCommandService(store, clock: () => Now);

        var created = await service.UpdateAsync(key, new UpdateStoryExtensionRequest(null, null, ["smoke"], "note", Now));
        Assert.NotEmpty(created.RowVersion);

        var updated = await service.UpdateAsync(key, new UpdateStoryExtensionRequest(
            Convert.ToBase64String(created.RowVersion), null, ["updated"], "note 2", Now.AddMinutes(1)));
        Assert.NotEqual(created.RowVersion, updated.RowVersion);

        await Assert.ThrowsAsync<ApplicationConcurrencyException>(() => service.UpdateAsync(key,
            new UpdateStoryExtensionRequest(Convert.ToBase64String(created.RowVersion), null, ["stale"], null, Now.AddMinutes(2))));
    }
}
