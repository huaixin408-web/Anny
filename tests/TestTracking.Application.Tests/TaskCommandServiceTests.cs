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
}
