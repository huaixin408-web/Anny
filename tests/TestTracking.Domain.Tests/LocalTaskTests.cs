using TestTracking.Domain;

namespace TestTracking.Domain.Tests;

public sealed class LocalTaskTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 6, 10, 0, 0, TimeSpan.FromHours(8));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_rejects_blank_title(string title)
    {
        Assert.Throws<ArgumentException>(() => CreateTask(title: title));
    }

    [Fact]
    public void Create_trims_title_and_owner()
    {
        var task = CreateTask(title: "  Verify payment  ", owner: "  SID-123  ");

        Assert.Equal("Verify payment", task.Title);
        Assert.Equal("SID-123", task.TestOwnerId);
    }

    [Fact]
    public void Create_rejects_missing_owner_and_overlong_title()
    {
        Assert.Throws<ArgumentException>(() => CreateTask(owner: " "));
        Assert.Throws<ArgumentException>(() => CreateTask(title: new string('x', 201)));
        Assert.Throws<ArgumentNullException>(() => CreateTask(title: null!));
        Assert.Throws<ArgumentNullException>(() => CreateTask(owner: null!));
    }

    [Fact]
    public void Create_rejects_an_empty_task_or_project_id()
    {
        Assert.Throws<ArgumentException>(() =>
            LocalTask.Create(Guid.Empty, "Verify payment", "SID-123", Guid.NewGuid(), Now));
        Assert.Throws<ArgumentException>(() =>
            LocalTask.Create(Guid.NewGuid(), "Verify payment", "SID-123", Guid.Empty, Now));
    }

    [Fact]
    public void Independent_local_task_can_have_no_project_until_linked()
    {
        var task = LocalTask.Create(Guid.NewGuid(), "Verify payment", "SID-123", null, Now);

        Assert.Null(task.ProjectId);
    }

    [Fact]
    public void Owner_identity_is_not_subject_to_the_title_length_limit()
    {
        var longIdentity = new string('s', 300);

        var task = CreateTask(owner: longIdentity);

        Assert.Equal(longIdentity, task.TestOwnerId);
    }

    [Fact]
    public void Rename_trims_title_and_rejects_invalid_values()
    {
        var task = CreateTask();

        task.Rename("  Renamed task  ", Now.AddMinutes(1));

        Assert.Equal("Renamed task", task.Title);
        Assert.Throws<ArgumentException>(() => task.Rename(" ", Now.AddMinutes(2)));
        Assert.Throws<ArgumentNullException>(() => task.Rename(null!, Now.AddMinutes(2)));
    }

    [Fact]
    public void Assign_owner_trims_identity_and_rejects_invalid_values()
    {
        var task = CreateTask();

        task.AssignTestOwner("  SID-456  ", Now.AddMinutes(1));

        Assert.Equal("SID-456", task.TestOwnerId);
        Assert.Throws<ArgumentException>(() => task.AssignTestOwner(" ", Now.AddMinutes(2)));
        Assert.Throws<ArgumentNullException>(() => task.AssignTestOwner(null!, Now.AddMinutes(2)));
    }

    [Fact]
    public void Notes_and_priority_can_be_updated_and_cleared()
    {
        var task = CreateTask();

        task.SetNotes("  Retest after deploy  ", Now.AddMinutes(1));
        task.SetPriority(2, Now.AddMinutes(2));
        Assert.Equal("Retest after deploy", task.Notes);
        Assert.Equal(2, task.Priority);

        task.SetNotes(" ", Now.AddMinutes(3));
        task.SetPriority(null, Now.AddMinutes(4));
        Assert.Null(task.Notes);
        Assert.Null(task.Priority);
    }

    [Fact]
    public void Notes_and_block_reason_reject_values_over_2000_characters()
    {
        var task = CreateTask();
        var tooLong = new string('x', 2001);

        Assert.Throws<ArgumentException>(() => task.SetNotes(tooLong, Now));
        Assert.Throws<ArgumentException>(() => task.ChangeStatus(WorkStatus.Blocked, Now, tooLong));
    }

    [Fact]
    public void Set_percent_accepts_only_zero_through_one_hundred()
    {
        var task = CreateTask();

        Assert.Throws<ArgumentOutOfRangeException>(() => task.SetPercentComplete(-1, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => task.SetPercentComplete(101, Now));

        task.SetPercentComplete(45, Now);
        Assert.Equal(45, task.PercentComplete);
        Assert.Equal(45, task.PreviousNonCompletedPercent);
    }

    [Fact]
    public void Set_tags_trims_deduplicates_case_insensitively_and_keeps_first_form()
    {
        var task = CreateTask();

        task.SetTags([" Smoke ", "api", "SMOKE", "API", " Release-1 "], Now);

        Assert.Equal(["Smoke", "api", "Release-1"], task.Tags);
    }

    [Fact]
    public void Tags_cannot_be_cast_back_to_a_mutable_collection()
    {
        var task = CreateTask();
        task.SetTags(["Smoke"], Now);

        var exposedCollection = Assert.IsAssignableFrom<ICollection<string>>(task.Tags);

        Assert.True(exposedCollection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => exposedCollection.Add("bypass-validation"));
        Assert.Equal(["Smoke"], task.Tags);
    }

    [Fact]
    public void Set_tags_rejects_invalid_count_or_length()
    {
        var task = CreateTask();

        Assert.Throws<ArgumentException>(() => task.SetTags(Enumerable.Range(1, 21).Select(i => $"tag-{i}"), Now));
        Assert.Throws<ArgumentException>(() => task.SetTags(["   "], Now));
        Assert.Throws<ArgumentException>(() => task.SetTags([new string('x', 51)], Now));
        Assert.Throws<ArgumentNullException>(() => task.SetTags(null!, Now));
    }

    [Fact]
    public void Set_schedule_requires_both_dates_and_an_ordered_inclusive_range()
    {
        var task = CreateTask();
        var start = new DateOnly(2026, 8, 6);

        Assert.Throws<ArgumentException>(() => task.SetSchedule(start, null, Now));
        Assert.Throws<ArgumentException>(() => task.SetSchedule(null, start, Now));
        Assert.Throws<ArgumentException>(() => task.SetSchedule(start, start.AddDays(-1), Now));

        task.SetSchedule(start, start, Now);
        Assert.Equal(start, task.PlannedStart);
        Assert.Equal(start, task.PlannedEnd);

        task.SetSchedule(null, null, Now);
        Assert.Null(task.PlannedStart);
        Assert.Null(task.PlannedEnd);
    }

    [Fact]
    public void Completing_forces_one_hundred_and_leaving_restores_previous_percent()
    {
        var task = CreateTask();
        task.SetPercentComplete(35, Now);
        var completedAt = Now.AddHours(1);

        task.ChangeStatus(WorkStatus.Completed, completedAt);

        Assert.Equal(100, task.PercentComplete);
        Assert.Equal(35, task.PreviousNonCompletedPercent);
        Assert.Equal(completedAt, task.CompletedAt);

        task.ChangeStatus(WorkStatus.InProgress, completedAt.AddHours(1));

        Assert.Equal(35, task.PercentComplete);
        Assert.Null(task.CompletedAt);
    }

    [Fact]
    public void Cancelling_records_timestamp_and_leaving_clears_it()
    {
        var task = CreateTask();

        task.ChangeStatus(WorkStatus.Cancelled, Now);
        Assert.Equal(Now, task.CancelledAt);

        task.ChangeStatus(WorkStatus.NotStarted, Now.AddHours(1));
        Assert.Null(task.CancelledAt);
    }

    [Fact]
    public void Entering_blocked_requires_a_new_or_explicitly_reused_reason()
    {
        var task = CreateTask();

        Assert.Throws<InvalidOperationException>(() => task.ChangeStatus(WorkStatus.Blocked, Now));

        task.ChangeStatus(WorkStatus.Blocked, Now, " Waiting for environment ");
        Assert.Equal("Waiting for environment", task.CurrentBlockReason);

        var exit = task.ChangeStatus(WorkStatus.InProgress, Now.AddHours(1));
        Assert.Equal("Waiting for environment", exit.ArchivedBlockReason);
        Assert.Null(task.CurrentBlockReason);

        Assert.Throws<InvalidOperationException>(() => task.ChangeStatus(WorkStatus.Blocked, Now.AddHours(2)));
        task.ChangeStatus(WorkStatus.Blocked, Now.AddHours(2), reusePreviousBlockReason: true);
        Assert.Equal("Waiting for environment", task.CurrentBlockReason);
    }

    [Fact]
    public void Same_blocked_status_keeps_null_reason_and_accepts_a_valid_replacement()
    {
        var task = CreateTask();
        task.ChangeStatus(WorkStatus.Blocked, Now, "First reason");

        var unchanged = task.ChangeStatus(WorkStatus.Blocked, Now.AddMinutes(1));

        Assert.Null(unchanged.ArchivedBlockReason);
        Assert.Equal("First reason", task.CurrentBlockReason);

        task.ChangeStatus(WorkStatus.Blocked, Now.AddMinutes(2), "  Replacement reason  ");
        Assert.Equal("Replacement reason", task.CurrentBlockReason);

        Assert.Throws<ArgumentException>(() =>
            task.ChangeStatus(WorkStatus.Blocked, Now.AddMinutes(3), " "));
        Assert.Equal("Replacement reason", task.CurrentBlockReason);
        Assert.Equal(Now.AddMinutes(2), task.LastHumanUpdatedAt);
    }

    [Fact]
    public void Change_status_rejects_an_unknown_local_status_without_mutating()
    {
        var task = CreateTask();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            task.ChangeStatus((WorkStatus)999, Now));

        Assert.Equal(WorkStatus.NotStarted, task.Status);
        Assert.Equal(Now, task.LastHumanUpdatedAt);
    }

    [Fact]
    public void Rejected_blocked_transition_does_not_partially_leave_completed()
    {
        var task = CreateTask();
        task.SetPercentComplete(40, Now);
        task.ChangeStatus(WorkStatus.Completed, Now.AddHours(1));

        Assert.Throws<InvalidOperationException>(() =>
            task.ChangeStatus(WorkStatus.Blocked, Now.AddHours(2)));

        Assert.Equal(WorkStatus.Completed, task.Status);
        Assert.Equal(100, task.PercentComplete);
        Assert.Equal(Now.AddHours(1), task.CompletedAt);
    }

    [Fact]
    public void Soft_delete_and_restore_are_domain_behaviors()
    {
        var task = CreateTask();

        task.SoftDelete(Now);
        Assert.True(task.IsDeleted);
        task.Restore(Now.AddMinutes(1));
        Assert.False(task.IsDeleted);
        Assert.Equal(Now.AddMinutes(1), task.LastHumanUpdatedAt);
    }

    [Fact]
    public void Story_link_can_reference_a_stable_historical_story_key()
    {
        var task = CreateTask();
        var key = TfsStableKey.Create(Guid.NewGuid(), Guid.NewGuid(), 1234);

        task.LinkStory(key, Now);

        Assert.Equal(key, task.LinkedStoryKey);
        Assert.Equal(key.ProjectId, task.ProjectId);
    }

    [Fact]
    public void Story_link_can_be_removed()
    {
        var task = CreateTask();
        task.LinkStory(TfsStableKey.Create(Guid.NewGuid(), Guid.NewGuid(), 1234), Now);

        task.UnlinkStory(Now.AddMinutes(1));

        Assert.Null(task.LinkedStoryKey);
        Assert.Equal(Now.AddMinutes(1), task.LastHumanUpdatedAt);
    }

    [Fact]
    public void Story_link_rejects_null()
    {
        var task = CreateTask();

        Assert.Throws<ArgumentNullException>(() => task.LinkStory(null!, Now));
    }

    [Fact]
    public void Human_changes_reject_a_timestamp_earlier_than_the_last_human_update()
    {
        var earlier = Now.AddTicks(-1);
        var story = TfsStableKey.Create(Guid.NewGuid(), Guid.NewGuid(), 1234);
        Action<LocalTask>[] mutations =
        [
            task => task.Rename("Renamed", earlier),
            task => task.AssignTestOwner("SID-456", earlier),
            task => task.SetNotes("Note", earlier),
            task => task.SetPriority(1, earlier),
            task => task.SetPercentComplete(10, earlier),
            task => task.SetTags(["Smoke"], earlier),
            task => task.SetSchedule(new DateOnly(2026, 8, 6), new DateOnly(2026, 8, 6), earlier),
            task => task.ChangeStatus(WorkStatus.InProgress, earlier),
            task => task.LinkStory(story, earlier),
            task => task.UnlinkStory(earlier),
            task => task.SoftDelete(earlier),
            task => task.Restore(earlier),
        ];

        foreach (var mutation in mutations)
        {
            var task = CreateTask();

            Assert.Throws<InvalidOperationException>(() => mutation(task));
            Assert.Equal(Now, task.LastHumanUpdatedAt);
        }
    }

    [Fact]
    public void Completed_and_cancelled_transitions_cannot_move_back_in_time()
    {
        var completed = CreateTask();
        Assert.Throws<InvalidOperationException>(() =>
            completed.ChangeStatus(WorkStatus.Completed, Now.AddTicks(-1)));
        Assert.Equal(WorkStatus.NotStarted, completed.Status);
        Assert.Null(completed.CompletedAt);

        var cancelled = CreateTask();
        Assert.Throws<InvalidOperationException>(() =>
            cancelled.ChangeStatus(WorkStatus.Cancelled, Now.AddTicks(-1)));
        Assert.Equal(WorkStatus.NotStarted, cancelled.Status);
        Assert.Null(cancelled.CancelledAt);
    }

    [Fact]
    public void Timeline_data_can_be_created_from_a_local_task()
    {
        var task = CreateTask();
        var date = new DateOnly(2026, 8, 6);
        task.SetSchedule(date, date, Now);
        task.ChangeStatus(WorkStatus.Completed, Now.AddMinutes(1));

        var timeline = task.ToTimelineData();

        Assert.Equal(WorkStatus.Completed, timeline.Status);
        Assert.Equal(date, timeline.PlannedStart);
        Assert.Equal(date, timeline.PlannedEnd);
        Assert.Equal(Now.AddMinutes(1), timeline.CompletedAt);
        Assert.Null(timeline.CancelledAt);
    }

    private static LocalTask CreateTask(string title = "Verify payment", string owner = "SID-123") =>
        LocalTask.Create(Guid.NewGuid(), title, owner, Guid.NewGuid(), Now);
}
