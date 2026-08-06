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
    public void Timeline_data_rejects_invalid_schedule_and_terminal_combinations()
    {
        var date = new DateOnly(2026, 8, 5);

        Assert.Throws<ArgumentException>(() =>
            TaskTimelineData.Create(WorkStatus.NotStarted, date, null, Wednesday));
        Assert.Throws<ArgumentException>(() =>
            TaskTimelineData.Create(WorkStatus.NotStarted, date, date.AddDays(-1), Wednesday));
        Assert.Throws<ArgumentException>(() =>
            TaskTimelineData.Create(WorkStatus.Completed, null, null, Wednesday));
        Assert.Throws<ArgumentException>(() =>
            TaskTimelineData.Create(WorkStatus.Cancelled, null, null, Wednesday));
        Assert.Throws<ArgumentException>(() =>
            TaskTimelineData.Create(WorkStatus.NotStarted, null, null, Wednesday, completedAt: Wednesday));
        Assert.Throws<ArgumentException>(() =>
            TaskTimelineData.Create(WorkStatus.Completed, null, null, Wednesday, completedAt: Wednesday.AddMinutes(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            TaskTimelineData.Create((WorkStatus)999, null, null, Wednesday));
    }

    [Fact]
    public void Temporal_rule_entry_points_reject_null()
    {
        Assert.Throws<ArgumentNullException>(() => TaskTemporalRules.IsActive(null!));
        Assert.Throws<ArgumentNullException>(() => TaskTemporalRules.IsCompletedThisWeek(null!, Wednesday));
        Assert.Throws<ArgumentNullException>(() => TaskTemporalRules.IsOverdue(null!, Wednesday));
        Assert.Throws<ArgumentNullException>(() => TaskTemporalRules.IsNextWeek(null!, Wednesday));
        Assert.Throws<ArgumentNullException>(() => TaskTemporalRules.IsUnscheduled(null!));
        Assert.Throws<ArgumentNullException>(() => TaskTemporalRules.IsStale(null!, Wednesday));
    }

    [Fact]
    public void Active_means_a_non_terminal_non_deleted_task()
    {
        Assert.True(TaskTemporalRules.IsActive(Item(WorkStatus.NotStarted)));
        Assert.True(TaskTemporalRules.IsActive(Item(WorkStatus.Blocked)));
        Assert.False(TaskTemporalRules.IsActive(Item(WorkStatus.Completed)));
        Assert.False(TaskTemporalRules.IsActive(Item(WorkStatus.Cancelled)));
        Assert.False(TaskTemporalRules.IsActive(Item(WorkStatus.InProgress, isDeleted: true)));
    }

    [Fact]
    public void Completed_this_week_uses_completed_timestamp_not_planned_dates()
    {
        var item = Item(
            WorkStatus.Completed,
            completedAt: new DateTimeOffset(2026, 8, 3, 0, 0, 0, TimeSpan.FromHours(8)));

        Assert.True(TaskTemporalRules.IsCompletedThisWeek(item, Wednesday));
        Assert.False(TaskTemporalRules.IsCompletedThisWeek(
            Item(
                WorkStatus.Completed,
                completedAt: new DateTimeOffset(2026, 8, 10, 0, 0, 0, TimeSpan.FromHours(8))),
            Wednesday));
    }

    [Fact]
    public void Overdue_uses_inclusive_planned_end_day_and_excludes_terminal_tasks()
    {
        Assert.True(TaskTemporalRules.IsOverdue(Item(WorkStatus.InProgress, new(2026, 8, 1), new(2026, 8, 4)), Wednesday));
        Assert.False(TaskTemporalRules.IsOverdue(Item(WorkStatus.InProgress, new(2026, 8, 1), new(2026, 8, 5)), Wednesday));
        Assert.False(TaskTemporalRules.IsOverdue(Item(WorkStatus.Completed, new(2026, 8, 1), new(2026, 8, 4)), Wednesday));
    }

    [Fact]
    public void Next_week_matches_an_inclusive_schedule_overlapping_next_week()
    {
        Assert.True(TaskTemporalRules.IsNextWeek(Item(WorkStatus.NotStarted, new(2026, 8, 9), new(2026, 8, 10)), Wednesday));
        Assert.True(TaskTemporalRules.IsNextWeek(Item(WorkStatus.NotStarted, new(2026, 8, 16), new(2026, 8, 17)), Wednesday));
        Assert.False(TaskTemporalRules.IsNextWeek(Item(WorkStatus.NotStarted, new(2026, 8, 17), new(2026, 8, 18)), Wednesday));
    }

    [Fact]
    public void Unscheduled_requires_both_dates_to_be_absent()
    {
        Assert.True(TaskTemporalRules.IsUnscheduled(Item(WorkStatus.NotStarted)));
        Assert.False(TaskTemporalRules.IsUnscheduled(Item(WorkStatus.NotStarted, new(2026, 8, 5), new(2026, 8, 5))));
    }

    [Fact]
    public void Stale_is_seven_times_twenty_four_hours_for_in_progress_or_blocked()
    {
        var threshold = Wednesday.AddDays(-7);

        Assert.True(TaskTemporalRules.IsStale(Item(WorkStatus.InProgress, lastHumanUpdatedAt: threshold), Wednesday));
        Assert.True(TaskTemporalRules.IsStale(Item(WorkStatus.Blocked, lastHumanUpdatedAt: threshold.AddMinutes(-1)), Wednesday));
        Assert.False(TaskTemporalRules.IsStale(Item(WorkStatus.InProgress, lastHumanUpdatedAt: threshold.AddSeconds(1)), Wednesday));
        Assert.False(TaskTemporalRules.IsStale(Item(WorkStatus.NotStarted, lastHumanUpdatedAt: threshold.AddDays(-1)), Wednesday));
    }

    private static TaskTimelineData Item(
        WorkStatus status,
        DateOnly? plannedStart = null,
        DateOnly? plannedEnd = null,
        DateTimeOffset? lastHumanUpdatedAt = null,
        DateTimeOffset? completedAt = null,
        bool isDeleted = false)
    {
        var terminalAt = completedAt ?? Wednesday;
        var updatedAt = lastHumanUpdatedAt ?? (terminalAt > Wednesday ? terminalAt : Wednesday);
        return TaskTimelineData.Create(
            status,
            plannedStart,
            plannedEnd,
            updatedAt,
            status == WorkStatus.Completed ? terminalAt : null,
            status == WorkStatus.Cancelled ? updatedAt : null,
            isDeleted);
    }
}
