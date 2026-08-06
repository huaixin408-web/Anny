namespace TestTracking.Domain;

public sealed class TaskTimelineData
{
    private TaskTimelineData(
        WorkStatus status,
        DateOnly? plannedStart,
        DateOnly? plannedEnd,
        DateTimeOffset lastHumanUpdatedAt,
        DateTimeOffset? completedAt,
        DateTimeOffset? cancelledAt,
        bool isDeleted)
    {
        Status = status;
        PlannedStart = plannedStart;
        PlannedEnd = plannedEnd;
        LastHumanUpdatedAt = lastHumanUpdatedAt;
        CompletedAt = completedAt;
        CancelledAt = cancelledAt;
        IsDeleted = isDeleted;
    }

    public WorkStatus Status { get; }

    public DateOnly? PlannedStart { get; }

    public DateOnly? PlannedEnd { get; }

    public DateTimeOffset LastHumanUpdatedAt { get; }

    public DateTimeOffset? CompletedAt { get; }

    public DateTimeOffset? CancelledAt { get; }

    public bool IsDeleted { get; }

    public static TaskTimelineData Create(
        WorkStatus status,
        DateOnly? plannedStart,
        DateOnly? plannedEnd,
        DateTimeOffset lastHumanUpdatedAt,
        DateTimeOffset? completedAt = null,
        DateTimeOffset? cancelledAt = null,
        bool isDeleted = false)
    {
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }

        if (plannedStart.HasValue != plannedEnd.HasValue)
        {
            throw new ArgumentException("Planned start and end must both be set or both be empty.");
        }

        if (plannedStart > plannedEnd)
        {
            throw new ArgumentException("Planned end cannot be before planned start.");
        }

        if (status == WorkStatus.Completed && completedAt is null)
        {
            throw new ArgumentException("A completed task requires a completion time.", nameof(completedAt));
        }

        if (status != WorkStatus.Completed && completedAt is not null)
        {
            throw new ArgumentException("Only a completed task can have a completion time.", nameof(completedAt));
        }

        if (status == WorkStatus.Cancelled && cancelledAt is null)
        {
            throw new ArgumentException("A cancelled task requires a cancellation time.", nameof(cancelledAt));
        }

        if (status != WorkStatus.Cancelled && cancelledAt is not null)
        {
            throw new ArgumentException("Only a cancelled task can have a cancellation time.", nameof(cancelledAt));
        }

        if (completedAt > lastHumanUpdatedAt)
        {
            throw new ArgumentException("Completion time cannot be later than the last human update.", nameof(completedAt));
        }

        if (cancelledAt > lastHumanUpdatedAt)
        {
            throw new ArgumentException("Cancellation time cannot be later than the last human update.", nameof(cancelledAt));
        }

        return new TaskTimelineData(
            status,
            plannedStart,
            plannedEnd,
            lastHumanUpdatedAt,
            completedAt,
            cancelledAt,
            isDeleted);
    }
}
