namespace TestTracking.Domain;

public sealed record TaskTimelineData(
    WorkStatus Status,
    DateOnly? PlannedStart,
    DateOnly? PlannedEnd,
    DateTimeOffset LastHumanUpdatedAt,
    DateTimeOffset? CompletedAt,
    bool IsDeleted);
