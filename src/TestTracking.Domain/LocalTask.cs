namespace TestTracking.Domain;

public sealed class LocalTask
{
    private const int MaximumTitleLength = 200;
    private const int MaximumLongTextLength = 2000;
    private const int MaximumTagCount = 20;
    private const int MaximumTagLength = 50;

    private readonly List<string> _tags = [];
    private readonly System.Collections.ObjectModel.ReadOnlyCollection<string> _readOnlyTags;
    private string? _previousBlockReason;

    private LocalTask(
        Guid id,
        string title,
        string testOwnerId,
        Guid? projectId,
        DateTimeOffset createdAt)
    {
        _readOnlyTags = _tags.AsReadOnly();
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Task ID cannot be empty.", nameof(id));
        }

        if (projectId == Guid.Empty)
        {
            throw new ArgumentException("Project ID cannot be empty.", nameof(projectId));
        }

        Id = id;
        Title = RequiredText(title, MaximumTitleLength, nameof(title));
        TestOwnerId = RequiredIdentity(testOwnerId, nameof(testOwnerId));
        ProjectId = projectId;
        Status = WorkStatus.NotStarted;
        LastHumanUpdatedAt = createdAt;
    }

    public Guid Id { get; }

    public string Title { get; private set; }

    public string TestOwnerId { get; private set; }

    public WorkStatus Status { get; private set; }

    public int PercentComplete { get; private set; }

    public DateOnly? PlannedStart { get; private set; }

    public DateOnly? PlannedEnd { get; private set; }

    public int? Priority { get; private set; }

    public Guid? ProjectId { get; private set; }

    public TfsStableKey? LinkedStoryKey { get; private set; }

    public IReadOnlyList<string> Tags => _readOnlyTags;

    public string? CurrentBlockReason { get; private set; }

    public string? Notes { get; private set; }

    public DateTimeOffset? CompletedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public DateTimeOffset LastHumanUpdatedAt { get; private set; }

    public bool IsDeleted { get; private set; }

    public int PreviousNonCompletedPercent { get; private set; }

    public static LocalTask Create(
        Guid id,
        string title,
        string testOwnerId,
        Guid? projectId,
        DateTimeOffset createdAt) =>
        new(id, title, testOwnerId, projectId, createdAt);

    /// <summary>Reconstructs a persisted aggregate without replaying timestamps.</summary>
    public static LocalTask Rehydrate(
        Guid id,
        string title,
        string testOwnerId,
        Guid? projectId,
        WorkStatus status,
        int percentComplete,
        int previousNonCompletedPercent,
        DateOnly? plannedStart,
        DateOnly? plannedEnd,
        int? priority,
        TfsStableKey? linkedStoryKey,
        IEnumerable<string> tags,
        string? currentBlockReason,
        string? notes,
        DateTimeOffset? completedAt,
        DateTimeOffset? cancelledAt,
        DateTimeOffset lastHumanUpdatedAt,
        bool isDeleted)
    {
        if (!Enum.IsDefined(status)) throw new ArgumentOutOfRangeException(nameof(status));
        if (percentComplete is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percentComplete));
        if (previousNonCompletedPercent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(previousNonCompletedPercent));
        if (status == WorkStatus.Completed && percentComplete != 100)
        {
            throw new InvalidOperationException("A completed task must remain at 100 percent.");
        }
        if (status != WorkStatus.Blocked && currentBlockReason is not null)
        {
            throw new InvalidOperationException("Only a blocked task can have a current block reason.");
        }
        if (linkedStoryKey is not null && projectId != linkedStoryKey.ProjectId)
        {
            throw new InvalidOperationException("A linked story requires the task project to match the story project.");
        }

        _ = TaskTimelineData.Create(status, plannedStart, plannedEnd, lastHumanUpdatedAt, completedAt, cancelledAt, isDeleted);
        var task = new LocalTask(id, title, testOwnerId, projectId, lastHumanUpdatedAt)
        {
            Status = status,
            PercentComplete = percentComplete,
            PreviousNonCompletedPercent = previousNonCompletedPercent,
            PlannedStart = plannedStart,
            PlannedEnd = plannedEnd,
            Priority = priority,
            LinkedStoryKey = linkedStoryKey,
            CurrentBlockReason = currentBlockReason,
            Notes = notes,
            CompletedAt = completedAt,
            CancelledAt = cancelledAt,
            IsDeleted = isDeleted,
        };
        task._tags.Clear();
        task._tags.AddRange(NormalizeTags(tags));
        if (status == WorkStatus.Blocked && string.IsNullOrWhiteSpace(currentBlockReason))
        {
            throw new InvalidOperationException("A persisted blocked task requires a block reason.");
        }

        return task;
    }

    public void Rename(string title, DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        Title = RequiredText(title, MaximumTitleLength, nameof(title));
        Touch(updatedAt);
    }

    public void AssignTestOwner(string testOwnerId, DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        TestOwnerId = RequiredIdentity(testOwnerId, nameof(testOwnerId));
        Touch(updatedAt);
    }

    public void SetNotes(string? notes, DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        Notes = OptionalText(notes, MaximumLongTextLength, nameof(notes));
        Touch(updatedAt);
    }

    public void SetPriority(int? priority, DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        Priority = priority;
        Touch(updatedAt);
    }

    public void SetPercentComplete(int percentComplete, DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        if (percentComplete is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(percentComplete), "Percent complete must be between 0 and 100.");
        }

        if (Status == WorkStatus.Completed && percentComplete != 100)
        {
            throw new InvalidOperationException("A completed task must remain at 100 percent.");
        }

        PercentComplete = percentComplete;
        if (Status != WorkStatus.Completed)
        {
            PreviousNonCompletedPercent = percentComplete;
        }

        Touch(updatedAt);
    }

    public void SetTags(IEnumerable<string> tags, DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        ArgumentNullException.ThrowIfNull(tags);

        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            var value = RequiredText(tag, MaximumTagLength, nameof(tags));
            if (seen.Add(value))
            {
                normalized.Add(value);
            }
        }

        if (normalized.Count > MaximumTagCount)
        {
            throw new ArgumentException($"A task can have at most {MaximumTagCount} tags.", nameof(tags));
        }

        _tags.Clear();
        _tags.AddRange(normalized);
        Touch(updatedAt);
    }

    public void SetSchedule(DateOnly? plannedStart, DateOnly? plannedEnd, DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        if (plannedStart.HasValue != plannedEnd.HasValue)
        {
            throw new ArgumentException("Planned start and end must both be set or both be empty.");
        }

        if (plannedStart > plannedEnd)
        {
            throw new ArgumentException("Planned end cannot be before planned start.");
        }

        PlannedStart = plannedStart;
        PlannedEnd = plannedEnd;
        Touch(updatedAt);
    }

    public StatusChangeResult ChangeStatus(
        WorkStatus newStatus,
        DateTimeOffset changedAt,
        string? blockReason = null,
        bool reusePreviousBlockReason = false)
    {
        if (!Enum.IsDefined(newStatus))
        {
            throw new ArgumentOutOfRangeException(nameof(newStatus));
        }

        EnsureHumanUpdateIsChronological(changedAt);

        if (Status == newStatus)
        {
            if (newStatus == WorkStatus.Blocked && blockReason is not null)
            {
                CurrentBlockReason = RequiredText(blockReason, MaximumLongTextLength, nameof(blockReason));
            }

            Touch(changedAt);
            return default;
        }

        var resolvedBlockReason = newStatus == WorkStatus.Blocked
            ? ResolveBlockReason(blockReason, reusePreviousBlockReason)
            : null;

        string? archivedBlockReason = null;
        if (Status == WorkStatus.Blocked)
        {
            archivedBlockReason = CurrentBlockReason;
            _previousBlockReason = CurrentBlockReason;
            CurrentBlockReason = null;
        }

        if (Status == WorkStatus.Completed)
        {
            CompletedAt = null;
            PercentComplete = PreviousNonCompletedPercent;
        }

        if (Status == WorkStatus.Cancelled)
        {
            CancelledAt = null;
        }

        if (newStatus == WorkStatus.Blocked)
        {
            CurrentBlockReason = resolvedBlockReason;
        }

        if (newStatus == WorkStatus.Completed)
        {
            PreviousNonCompletedPercent = PercentComplete;
            PercentComplete = 100;
            CompletedAt = changedAt;
        }

        if (newStatus == WorkStatus.Cancelled)
        {
            CancelledAt = changedAt;
        }

        Status = newStatus;
        Touch(changedAt);
        return new StatusChangeResult(archivedBlockReason);
    }

    public void LinkStory(TfsStableKey storyKey, DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        ArgumentNullException.ThrowIfNull(storyKey);
        LinkedStoryKey = storyKey;
        ProjectId = storyKey.ProjectId;
        Touch(updatedAt);
    }

    public void UnlinkStory(DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        LinkedStoryKey = null;
        Touch(updatedAt);
    }

    public void SoftDelete(DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        IsDeleted = true;
        Touch(updatedAt);
    }

    public void Restore(DateTimeOffset updatedAt)
    {
        EnsureHumanUpdateIsChronological(updatedAt);
        IsDeleted = false;
        Touch(updatedAt);
    }

    public TaskTimelineData ToTimelineData() =>
        TaskTimelineData.Create(
            Status,
            PlannedStart,
            PlannedEnd,
            LastHumanUpdatedAt,
            CompletedAt,
            CancelledAt,
            IsDeleted);

    private string ResolveBlockReason(string? newReason, bool reusePreviousBlockReason)
    {
        if (!string.IsNullOrWhiteSpace(newReason))
        {
            return RequiredText(newReason, MaximumLongTextLength, nameof(newReason));
        }

        if (reusePreviousBlockReason && _previousBlockReason is not null)
        {
            return _previousBlockReason;
        }

        throw new InvalidOperationException("Entering Blocked requires a new reason or explicit reuse of the previous reason.");
    }

    private static string RequiredText(string value, int maximumLength, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Length > maximumLength)
        {
            throw new ArgumentException($"Value must contain 1 to {maximumLength} characters after trimming.", parameterName);
        }

        return trimmed;
    }

    private static IReadOnlyList<string> NormalizeTags(IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            var value = RequiredText(tag, MaximumTagLength, nameof(tags));
            if (seen.Add(value)) normalized.Add(value);
        }

        if (normalized.Count > MaximumTagCount) throw new ArgumentException($"A task can have at most {MaximumTagCount} tags.", nameof(tags));
        return normalized;
    }

    private static string RequiredIdentity(string value, string parameterName)
    {
        ArgumentNullException.ThrowIfNull(value, parameterName);
        var trimmed = value.Trim();
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Value is required.", parameterName);
        }

        return trimmed;
    }

    private static string? OptionalText(string? value, int maximumLength, string parameterName)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maximumLength)
        {
            throw new ArgumentException($"Value cannot exceed {maximumLength} characters after trimming.", parameterName);
        }

        return trimmed.Length == 0 ? null : trimmed;
    }

    private void EnsureHumanUpdateIsChronological(DateTimeOffset updatedAt)
    {
        if (updatedAt < LastHumanUpdatedAt)
        {
            throw new InvalidOperationException("Human update time cannot be earlier than the previous human update.");
        }
    }

    private void Touch(DateTimeOffset updatedAt) => LastHumanUpdatedAt = updatedAt;
}
