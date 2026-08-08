using TestTracking.Application.Commands;
using TestTracking.Application.Queries;
using TestTracking.Domain;

namespace TestTracking.Web.Controllers;

public sealed class CreateTaskBody
{
    public string? Title { get; init; }
    public string? TestOwnerId { get; init; }
    public Guid? ProjectId { get; init; }
    public IReadOnlyCollection<string>? Tags { get; init; }
    public string? Notes { get; init; }
    public int? Priority { get; init; }
    public DateOnly? PlannedStart { get; init; }
    public DateOnly? PlannedEnd { get; init; }
    public int? Percent { get; init; }
    public WorkStatus? Status { get; init; }
    public string? BlockReason { get; init; }
    public TfsStableKeyBody? LinkedStory { get; init; }
}

public sealed class UpdateTaskBody
{
    public string? RowVersion { get; init; }
    public string? Title { get; init; }
    public string? TestOwnerId { get; init; }
    public Guid? ProjectId { get; init; }
    public IReadOnlyCollection<string>? Tags { get; init; }
    public string? Notes { get; init; }
    public int? Priority { get; init; }
    public DateOnly? PlannedStart { get; init; }
    public DateOnly? PlannedEnd { get; init; }
    public int? Percent { get; init; }
    public WorkStatus? Status { get; init; }
    public string? BlockReason { get; init; }
    public bool ReusePreviousBlockReason { get; init; }
    public TfsStableKeyBody? LinkedStory { get; init; }
    public bool UnlinkStory { get; init; }
}

public sealed class TfsStableKeyBody
{
    public Guid CollectionId { get; init; }
    public Guid ProjectId { get; init; }
    public int WorkItemId { get; init; }

    public TfsStableKey ToDomain() => TfsStableKey.Create(CollectionId, ProjectId, WorkItemId);
}

public sealed class RowVersionBody
{
    public string? RowVersion { get; init; }
}

public sealed class StoryExtensionBody
{
    public string? RowVersion { get; init; }
    public string? TestOwnerId { get; init; }
    public IReadOnlyCollection<string>? Tags { get; init; }
    public string? Notes { get; init; }
}

internal static class ApiModelMapper
{
    public static UnifiedTaskDto ToDto(LocalTaskCommandResult result, IUserDirectory? users = null)
    {
        var task = result.Task;
        return new UnifiedTaskDto
        {
            Source = TaskSource.Local,
            StableId = task.Id.ToString("D"),
            Title = task.Title,
            ProjectId = task.ProjectId,
            TestOwnerId = task.TestOwnerId,
            Status = task.Status,
            Percent = task.PercentComplete,
            PlannedStart = task.PlannedStart,
            PlannedEnd = task.PlannedEnd,
            CompletedAt = task.CompletedAt,
            LastHumanUpdatedAt = task.LastHumanUpdatedAt,
            Priority = task.Priority,
            Tags = task.Tags.ToArray(),
            Notes = task.Notes,
            BlockReason = task.CurrentBlockReason,
            TfsTestSummary = null,
            RowVersion = Convert.ToBase64String(result.RowVersion),
            RiskFlags = new RiskFlagsDto(
                task.Status == WorkStatus.Blocked,
                false,
                string.IsNullOrWhiteSpace(task.TestOwnerId),
                false,
                false),
        };
    }
}
