namespace TestTracking.Domain;

public static class TaskTemporalRules
{
    private static readonly TimeZoneInfo ShanghaiTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");

    public static bool IsActive(TaskTimelineData task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return !task.IsDeleted && task.Status is not WorkStatus.Completed and not WorkStatus.Cancelled;
    }

    public static bool IsCompletedThisWeek(TaskTimelineData task, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(task);
        var week = WeekWindow.ForShanghai(now);
        return !task.IsDeleted &&
               task.Status == WorkStatus.Completed &&
               task.CompletedAt is { } completedAt &&
               week.Contains(completedAt);
    }

    public static bool IsOverdue(TaskTimelineData task, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (!IsActive(task) || task.PlannedEnd is not { } plannedEnd)
        {
            return false;
        }

        return plannedEnd < ShanghaiDate(now);
    }

    public static bool IsNextWeek(TaskTimelineData task, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (!IsActive(task) ||
            task.PlannedStart is not { } plannedStart ||
            task.PlannedEnd is not { } plannedEnd)
        {
            return false;
        }

        var thisWeek = WeekWindow.ForShanghai(now);
        var nextWeekStart = DateOnly.FromDateTime(thisWeek.EndExclusive.DateTime);
        var nextWeekEnd = nextWeekStart.AddDays(6);
        return plannedStart <= nextWeekEnd && plannedEnd >= nextWeekStart;
    }

    public static bool IsUnscheduled(TaskTimelineData task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return !task.IsDeleted &&
               task.Status is not WorkStatus.Completed and not WorkStatus.Cancelled &&
               task.PlannedStart is null &&
               task.PlannedEnd is null;
    }

    public static bool IsStale(TaskTimelineData task, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(task);
        return !task.IsDeleted &&
               task.Status is WorkStatus.InProgress or WorkStatus.Blocked &&
               now - task.LastHumanUpdatedAt >= TimeSpan.FromDays(7);
    }

    private static DateOnly ShanghaiDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, ShanghaiTimeZone).DateTime);
}
