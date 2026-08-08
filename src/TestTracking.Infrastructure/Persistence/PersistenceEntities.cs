using System.ComponentModel.DataAnnotations.Schema;
using TestTracking.Domain;

namespace TestTracking.Infrastructure.Persistence;

public sealed class TrackedUserEntity
{
    public required string ImmutableId { get; init; }
    public required string DisplayName { get; set; }
    public required string Email { get; set; }
    public bool IsActive { get; set; }
}

public sealed class ProjectEntity
{
    public Guid ProjectId { get; init; }
    public required string Name { get; set; }
    public bool IsActive { get; set; }
}

public sealed class LocalTaskEntity
{
    public Guid Id { get; init; }
    public required string Title { get; set; }
    public required string TestOwnerId { get; set; }
    public WorkStatus Status { get; set; }
    public int PercentComplete { get; set; }
    public int PreviousNonCompletedPercent { get; set; }
    public DateOnly? PlannedStart { get; set; }
    public DateOnly? PlannedEnd { get; set; }
    public int? Priority { get; set; }
    public Guid ProjectId { get; init; }
    public Guid? LinkedStoryCollectionId { get; set; }
    public Guid? LinkedStoryProjectId { get; set; }
    public int? LinkedStoryWorkItemId { get; set; }
    public string? CurrentBlockReason { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public DateTimeOffset LastHumanUpdatedAt { get; set; }
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public ICollection<LocalTaskTagEntity> Tags { get; } = new List<LocalTaskTagEntity>();
}

public sealed class LocalTaskTagEntity
{
    private LocalTaskTagEntity()
    {
    }

    private LocalTaskTagEntity(Guid localTaskId, string name, string normalizedName)
    {
        LocalTaskId = localTaskId;
        Name = name;
        NormalizedName = normalizedName;
    }

    public Guid LocalTaskId { get; private init; }
    public string Name { get; private init; } = string.Empty;
    public string NormalizedName { get; private init; } = string.Empty;
    public LocalTaskEntity? LocalTask { get; private set; }

    public static LocalTaskTagEntity Create(Guid localTaskId, string name)
    {
        if (localTaskId == Guid.Empty)
        {
            throw new ArgumentException("Task ID cannot be empty.", nameof(localTaskId));
        }

        ArgumentNullException.ThrowIfNull(name);
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > 50)
        {
            throw new ArgumentException("A tag must contain 1 to 50 characters after trimming.", nameof(name));
        }

        return new LocalTaskTagEntity(localTaskId, trimmed, trimmed.ToUpperInvariant());
    }
}

public sealed class StoryExtensionEntity
{
    public Guid CollectionId { get; init; }
    public Guid ProjectId { get; init; }
    public int WorkItemId { get; init; }
    public string? TestOwnerId { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset LastHumanUpdatedAt { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public ICollection<StoryExtensionTagEntity> Tags { get; } = new List<StoryExtensionTagEntity>();
}

public sealed class StoryExtensionTagEntity
{
    private StoryExtensionTagEntity()
    {
    }

    private StoryExtensionTagEntity(Guid collectionId, Guid projectId, int workItemId, string name, string normalizedName)
    {
        CollectionId = collectionId;
        ProjectId = projectId;
        WorkItemId = workItemId;
        Name = name;
        NormalizedName = normalizedName;
    }

    public Guid CollectionId { get; private init; }
    public Guid ProjectId { get; private init; }
    public int WorkItemId { get; private init; }
    public string Name { get; private init; } = string.Empty;
    public string NormalizedName { get; private init; } = string.Empty;
    public StoryExtensionEntity? StoryExtension { get; private set; }

    public static StoryExtensionTagEntity Create(Guid collectionId, Guid projectId, int workItemId, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > 50)
        {
            throw new ArgumentException("A tag must contain 1 to 50 characters after trimming.", nameof(name));
        }

        return new StoryExtensionTagEntity(
            collectionId,
            projectId,
            workItemId,
            trimmed,
            trimmed.ToUpperInvariant());
    }
}

public sealed class SyncConfigurationEntity
{
    public Guid Id { get; init; }
    public Guid ConfigVersion { get; init; }
    public required string Name { get; set; }
    public required string SecretReference { get; set; }
    public bool IsActive { get; set; }
}

public sealed class SyncScopeEntity
{
    public Guid Id { get; init; }
    public Guid ConfigurationId { get; init; }
    public Guid ConfigVersion { get; init; }
    public Guid CollectionId { get; init; }
    public Guid ProjectId { get; init; }
    public required string ScopeNodeId { get; init; }
}

public sealed class TestPlanSelectionEntity
{
    public Guid Id { get; init; }
    public Guid ConfigurationId { get; init; }
    public Guid ConfigVersion { get; init; }
    public Guid CollectionId { get; init; }
    public Guid ProjectId { get; init; }
    public int PlanId { get; init; }
}

public sealed class StateMappingEntity
{
    public Guid Id { get; init; }
    public Guid ConfigurationId { get; init; }
    public Guid ConfigVersion { get; init; }
    public required string TfsState { get; init; }
    public WorkStatus WorkStatus { get; init; }
}

public sealed class IdentityMappingEntity
{
    public Guid Id { get; init; }
    public Guid ConfigurationId { get; init; }
    public Guid ConfigVersion { get; init; }
    public required string TfsIdentityId { get; init; }
    public required string AdImmutableId { get; init; }
}

public sealed class AuditEventEntity
{
    public long Id { get; set; }
    public required string ObjectType { get; init; }
    public required string ObjectId { get; init; }
    public required string Operation { get; init; }
    public string? BeforeJson { get; init; }
    public string? AfterJson { get; init; }
    public required string ActorImmutableId { get; init; }
    public required string ActorDisplayName { get; init; }
    public DateTimeOffset OccurredAt { get; init; }
    public required string RequestId { get; init; }
}

public enum SyncRunStatus
{
    Running,
    Succeeded,
    Failed,
    Skipped,
    Cancelled,
}

public sealed class SyncRunEntity
{
    public Guid RunId { get; init; }
    public Guid ConfigVersion { get; init; }
    public DateTimeOffset AttemptedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; set; }
    public SyncRunStatus Status { get; set; }
    public bool StageCompleted { get; set; }
    public Guid? StagedSnapshotId { get; set; }
    public string ConfiguredPlanIdsJson { get; set; } = "[]";
    public string? SanitizedError { get; set; }
    public string Counts { get; set; } = "{}";
}

public sealed class PublishedSnapshotEntity
{
    public Guid SnapshotId { get; init; }
    public Guid RunId { get; init; }
    public Guid ConfigVersion { get; init; }
    public DateTimeOffset PublishedAt { get; init; }
    public bool IsCurrent { get; set; }
    public bool IsPrevious { get; set; }
    public string ConfiguredPlanIdsJson { get; set; } = "[]";
}

[NotMapped]
public abstract class SnapshotStoryEntityBase
{
    public Guid SnapshotId { get; init; }
    public Guid RunId { get; init; }
    public Guid CollectionId { get; init; }
    public Guid ProjectId { get; init; }
    public int WorkItemId { get; init; }
    public string? Title { get; set; }
    public string? State { get; set; }
    public string? AreaPath { get; set; }
    public string? IterationPath { get; set; }
    public DateTimeOffset? ChangedDate { get; set; }
    public DateTimeOffset? EnteredMappedCompletedAt { get; set; }
    public bool IsHistorical { get; set; }
    public string FieldsJson { get; set; } = "{}";
    public string ScopeIdsJson { get; set; } = "[]";
    public DateOnly? IterationStartDate { get; set; }
    public DateOnly? IterationFinishDate { get; set; }
    public string RelationsJson { get; set; } = "[]";
}

public sealed class StagingStoryEntity : SnapshotStoryEntityBase
{
}

public sealed class PublishedStoryEntity : SnapshotStoryEntityBase
{
}

[NotMapped]
public abstract class SnapshotTestCaseEntityBase
{
    public Guid SnapshotId { get; init; }
    public Guid RunId { get; init; }
    public Guid CollectionId { get; init; }
    public Guid ProjectId { get; init; }
    public int WorkItemId { get; init; }
    public bool IsHistorical { get; set; }
}

public sealed class StagingTestCaseEntity : SnapshotTestCaseEntityBase
{
}

public sealed class PublishedTestCaseEntity : SnapshotTestCaseEntityBase
{
}

[NotMapped]
public abstract class SnapshotStoryTestCaseLinkEntityBase
{
    public Guid SnapshotId { get; init; }
    public Guid RunId { get; init; }
    public Guid StoryCollectionId { get; init; }
    public Guid StoryProjectId { get; init; }
    public int StoryWorkItemId { get; init; }
    public Guid TestCaseCollectionId { get; init; }
    public Guid TestCaseProjectId { get; init; }
    public int TestCaseWorkItemId { get; init; }
    public string? Relation { get; set; }
}

public sealed class StagingStoryTestCaseLinkEntity : SnapshotStoryTestCaseLinkEntityBase
{
}

public sealed class PublishedStoryTestCaseLinkEntity : SnapshotStoryTestCaseLinkEntityBase
{
}

[NotMapped]
public abstract class SnapshotTestResultEntityBase
{
    public Guid SnapshotId { get; init; }
    public Guid RunId { get; init; }
    public Guid CollectionId { get; init; }
    public Guid ProjectId { get; init; }
    public int TestCaseId { get; init; }
    public int PlanId { get; init; }
    public long ResultId { get; init; }
    public string Outcome { get; set; } = string.Empty;
    public DateTimeOffset? CompletedDate { get; set; }
}

public sealed class StagingTestResultEntity : SnapshotTestResultEntityBase
{
}

public sealed class PublishedTestResultEntity : SnapshotTestResultEntityBase
{
}
