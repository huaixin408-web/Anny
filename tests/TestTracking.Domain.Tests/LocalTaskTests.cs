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
    }

    [Fact]
    public void Owner_identity_is_not_subject_to_the_title_length_limit()
    {
        var longIdentity = new string('s', 300);

        var task = CreateTask(owner: longIdentity);

        Assert.Equal(longIdentity, task.TestOwnerId);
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
        var key = new TfsStableKey(Guid.NewGuid(), Guid.NewGuid(), 1234);

        task.LinkStory(key, Now);

        Assert.Equal(key, task.LinkedStoryKey);
    }

    private static LocalTask CreateTask(string title = "Verify payment", string owner = "SID-123") =>
        LocalTask.Create(Guid.NewGuid(), title, owner, Guid.NewGuid(), Now);
}
