using TestTracking.Domain;

namespace TestTracking.Application.Queries;

public enum TaskSource
{
    Tfs,
    Local,
}

/// <summary>One row supplied by a read adapter.  The application layer never depends on EF entities.</summary>
public sealed record UnifiedTaskRow
{
    public required TaskSource Source { get; init; }
    public required string StableId { get; init; }
    public required string Title { get; init; }
    public Guid? ProjectId { get; init; }
    public string? ProjectName { get; init; }
    public string? TestOwnerId { get; init; }
    public string? TestOwnerName { get; init; }
    public bool? TestOwnerIsActive { get; init; }
    public WorkStatus? Status { get; init; }
    public bool IsStateUnmapped { get; init; }
    public int? PercentComplete { get; init; }
    public DateOnly? PlannedStart { get; init; }
    public DateOnly? PlannedEnd { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public DateTimeOffset? LastHumanUpdatedAt { get; init; }
    public DateTimeOffset? ChangedAt { get; init; }
    public int? Priority { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Notes { get; init; }
    public string? BlockReason { get; init; }
    public string? TfsState { get; init; }
    public bool IsHistorical { get; init; }
    public TfsTestSummaryDto? TfsTestSummary { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public bool IsDeleted { get; init; }
    public Guid? LinkedStoryCollectionId { get; init; }
    public Guid? LinkedStoryProjectId { get; init; }
    public int? LinkedStoryWorkItemId { get; init; }
}

public sealed record TfsTestSummaryDto(
    int Total,
    int Executed,
    int Passed,
    int Failed,
    int Blocked,
    int NotRun,
    decimal? PassRate)
{
    public static TfsTestSummaryDto Empty { get; } = new(0, 0, 0, 0, 0, 0, null);
}

public sealed record RiskFlagsDto(
    bool IsBlocked,
    bool IsOverdue,
    bool IsUnassigned,
    bool IsStale,
    bool IsStateUnmapped,
    bool HasNoProject = false,
    bool HasInactiveOwner = false)
{
    public bool Any => IsBlocked || IsOverdue || IsUnassigned || IsStale || IsStateUnmapped || HasNoProject || HasInactiveOwner;
}

public sealed record UnifiedTaskDto
{
    public required TaskSource Source { get; init; }
    public required string StableId { get; init; }
    public required string Title { get; init; }
    public Guid? ProjectId { get; init; }
    public string? ProjectName { get; init; }
    public string? TestOwnerId { get; init; }
    public string? TestOwnerName { get; init; }
    public bool? TestOwnerIsActive { get; init; }
    public WorkStatus? Status { get; init; }
    public bool IsStateUnmapped { get; init; }
    public int? Percent { get; init; }
    public DateOnly? PlannedStart { get; init; }
    public DateOnly? PlannedEnd { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public DateTimeOffset? LastHumanUpdatedAt { get; init; }
    public int? Priority { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Notes { get; init; }
    public string? BlockReason { get; init; }
    public string? TfsState { get; init; }
    public bool IsHistorical { get; init; }
    public TfsTestSummaryDto? TfsTestSummary { get; init; }
    public string RowVersion { get; init; } = string.Empty;
    public RiskFlagsDto RiskFlags { get; init; } = new(false, false, false, false, false);

    // A convenience alias used by clients which prefer the more explicit name.
    public int? PercentComplete => Percent;
}

public sealed record DashboardFilter
{
    public DateOnly? DateFrom { get; init; }
    public DateOnly? DateTo { get; init; }
    public Guid? ProjectId { get; init; }
    public string? OwnerId { get; init; }
    public WorkStatus? Status { get; init; }
    public TaskSource? Source { get; init; }
    public string? Tag { get; init; }
    public string? TfsState { get; init; }
    public bool IncludeHistorical { get; init; }

    public bool HasDateRange => DateFrom is not null || DateTo is not null;
}

public sealed record DashboardMetrics(
    int Active,
    int CompletedThisWeek,
    int Blocked,
    int Overdue);

public sealed record AttentionItem(
    UnifiedTaskDto Task,
    IReadOnlyList<string> Reasons);

public sealed record MemberSummary(
    string? OwnerId,
    string OwnerName,
    int InProgress,
    int Blocked,
    int CompletedThisWeek,
    int Active,
    bool IsEstimate = false);

public sealed record DistributionItem(string Key, string Label, int Count);

public sealed record MeetingMemberView(
    string? OwnerId,
    string OwnerName,
    IReadOnlyList<UnifiedTaskDto> InProgress,
    IReadOnlyList<UnifiedTaskDto> CompletedThisWeek,
    IReadOnlyList<UnifiedTaskDto> NextWeek,
    IReadOnlyList<UnifiedTaskDto> Blocked,
    IReadOnlyList<UnifiedTaskDto> Unscheduled);

public sealed record DashboardResult(
    DashboardFilter Filter,
    DashboardMetrics Metrics,
    IReadOnlyList<AttentionItem> Attention,
    IReadOnlyList<MemberSummary> Members,
    IReadOnlyList<DistributionItem> StatusDistribution,
    IReadOnlyList<DistributionItem> ProjectDistribution,
    IReadOnlyList<UnifiedTaskDto> Recent,
    IReadOnlyList<MeetingMemberView> Meeting,
    IReadOnlyList<UnifiedTaskDto> Tasks);

public sealed record TaskPage(
    IReadOnlyList<UnifiedTaskDto> Items,
    int TotalCount,
    int Page,
    int PageSize);

public interface IUnifiedTaskReadStore
{
    Task<IReadOnlyList<UnifiedTaskRow>> ReadAsync(CancellationToken cancellationToken = default);
}

public interface IUnifiedTaskRecycleBinReadStore
{
    Task<IReadOnlyList<UnifiedTaskRow>> ReadRecycleBinAsync(CancellationToken cancellationToken = default);
}

public sealed class InMemoryUnifiedTaskReadStore : IUnifiedTaskReadStore, IUnifiedTaskRecycleBinReadStore
{
    private readonly object _gate = new();
    private readonly List<UnifiedTaskRow> _rows;

    public InMemoryUnifiedTaskReadStore(IEnumerable<UnifiedTaskRow>? rows = null)
    {
        _rows = rows?.ToList() ?? [];
    }

    public IReadOnlyList<UnifiedTaskRow> Rows
    {
        get { lock (_gate) return _rows.ToArray(); }
    }

    public Task<IReadOnlyList<UnifiedTaskRow>> ReadAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<UnifiedTaskRow>>(_rows.ToArray());
        }
    }

    public Task<IReadOnlyList<UnifiedTaskRow>> ReadRecycleBinAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<UnifiedTaskRow>>(_rows.Where(row => row.Source == TaskSource.Local && row.IsDeleted).ToArray());
        }
    }

    public void Replace(IEnumerable<UnifiedTaskRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        lock (_gate)
        {
            _rows.Clear();
            _rows.AddRange(rows);
        }
    }
}

public interface IUnifiedTaskQuery
{
    Task<DashboardResult> GetDashboardAsync(
        DashboardFilter? filter = null,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default);

    Task<TaskPage> ListAsync(
        DashboardFilter? filter = null,
        int page = 1,
        int pageSize = 100,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UnifiedTaskDto>> GetRecycleBinAsync(CancellationToken cancellationToken = default);
}
