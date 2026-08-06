using TestTracking.Domain;

namespace TestTracking.Domain.Tests;

public sealed class TaskTemporalRulesTests
{
    private static readonly DateTimeOffset Wednesday = new(2026, 8, 5, 12, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Week_window_uses_shanghai_monday_boundaries_for_any_input_offset()
    {
        var utcInstant = Wednesday.ToUniversalTime();

        var week = WeekWindow.ForShanghai(utcInstant);

        Assert.Equal(new DateTimeOffset(2026, 8, 3, 0, 0, 0, TimeSpan.FromHours(8)), week.Start);
        Assert.Equal(new DateTimeOffset(2026, 8, 10, 0, 0, 0, TimeSpan.FromHours(8)), week.EndExclusive);
        Assert.True(week.Contains(new DateTimeOffset(2026, 8, 9, 23, 59, 59, TimeSpan.FromHours(8))));
        Assert.False(week.Contains(week.EndExclusive));
    }

    [Fact]
    public void Active_means_a_non_terminal_non_deleted_task()
    {
        Assert.True(TaskTemporalRules.IsActive(Item(WorkStatus.NotStarted), Wednesday));
        Assert.True(TaskTemporalRules.IsActive(Item(WorkStatus.Blocked), Wednesday));
        Assert.False(TaskTemporalRules.IsActive(Item(WorkStatus.Completed), Wednesday));
        Assert.False(TaskTemporalRules.IsActive(Item(WorkStatus.Cancelled), Wednesday));
        Assert.False(TaskTemporalRules.IsActive(Item(WorkStatus.InProgress) with { IsDeleted = true }, Wednesday));
    }

    [Fact]
    public void Completed_this_week_uses_completed_timestamp_not_planned_dates()
    {
        var item = Item(WorkStatus.Completed) with { CompletedAt = new DateTimeOffset(2026, 8, 3, 0, 0, 0, TimeSpan.FromHours(8)) };

        Assert.True(TaskTemporalRules.IsCompletedThisWeek(item, Wednesday));
        Assert.False(TaskTemporalRules.IsCompletedThisWeek(item with { CompletedAt = new DateTimeOffset(2026, 8, 10, 0, 0, 0, TimeSpan.FromHours(8)) }, Wednesday));
    }

    [Fact]
    public void Overdue_uses_inclusive_planned_end_day_and_excludes_terminal_tasks()
    {
        Assert.True(TaskTemporalRules.IsOverdue(Item(WorkStatus.InProgress) with { PlannedStart = new(2026, 8, 1), PlannedEnd = new(2026, 8, 4) }, Wednesday));
        Assert.False(TaskTemporalRules.IsOverdue(Item(WorkStatus.InProgress) with { PlannedStart = new(2026, 8, 1), PlannedEnd = new(2026, 8, 5) }, Wednesday));
        Assert.False(TaskTemporalRules.IsOverdue(Item(WorkStatus.Completed) with { PlannedStart = new(2026, 8, 1), PlannedEnd = new(2026, 8, 4) }, Wednesday));
    }

    [Fact]
    public void Next_week_matches_an_inclusive_schedule_overlapping_next_week()
    {
        Assert.True(TaskTemporalRules.IsNextWeek(Item(WorkStatus.NotStarted) with { PlannedStart = new(2026, 8, 9), PlannedEnd = new(2026, 8, 10) }, Wednesday));
        Assert.True(TaskTemporalRules.IsNextWeek(Item(WorkStatus.NotStarted) with { PlannedStart = new(2026, 8, 16), PlannedEnd = new(2026, 8, 17) }, Wednesday));
        Assert.False(TaskTemporalRules.IsNextWeek(Item(WorkStatus.NotStarted) with { PlannedStart = new(2026, 8, 17), PlannedEnd = new(2026, 8, 18) }, Wednesday));
    }

    [Fact]
    public void Unscheduled_requires_both_dates_to_be_absent()
    {
        Assert.True(TaskTemporalRules.IsUnscheduled(Item(WorkStatus.NotStarted)));
        Assert.False(TaskTemporalRules.IsUnscheduled(Item(WorkStatus.NotStarted) with { PlannedStart = new(2026, 8, 5), PlannedEnd = new(2026, 8, 5) }));
    }

    [Fact]
    public void Stale_is_seven_times_twenty_four_hours_for_in_progress_or_blocked()
    {
        var threshold = Wednesday.AddDays(-7);

        Assert.True(TaskTemporalRules.IsStale(Item(WorkStatus.InProgress) with { LastHumanUpdatedAt = threshold }, Wednesday));
        Assert.True(TaskTemporalRules.IsStale(Item(WorkStatus.Blocked) with { LastHumanUpdatedAt = threshold.AddMinutes(-1) }, Wednesday));
        Assert.False(TaskTemporalRules.IsStale(Item(WorkStatus.InProgress) with { LastHumanUpdatedAt = threshold.AddSeconds(1) }, Wednesday));
        Assert.False(TaskTemporalRules.IsStale(Item(WorkStatus.NotStarted) with { LastHumanUpdatedAt = threshold.AddDays(-1) }, Wednesday));
    }

    private static TaskTimelineData Item(WorkStatus status) =>
        new(status, null, null, Wednesday, null, false);
}
