using TestTracking.Domain;

namespace TestTracking.Application.Queries;

public sealed class UnifiedTaskQueryService : IUnifiedTaskQuery
{
    private readonly IUnifiedTaskReadStore _store;
    private readonly Func<DateTimeOffset> _clock;

    public UnifiedTaskQueryService(IUnifiedTaskReadStore store, Func<DateTimeOffset>? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<DashboardResult> GetDashboardAsync(
        DashboardFilter? filter = null,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveFilter = filter ?? new DashboardFilter();
        var instant = now ?? _clock();
        var rows = await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
        var filteredRows = rows.Where(row => Matches(row, effectiveFilter)).ToArray();
        var tasks = filteredRows.Select(row => ToDto(row, instant)).ToArray();

        var metrics = new DashboardMetrics(
            tasks.Count(IsActive),
            tasks.Count(task => IsCompletedThisWeek(task, instant)),
            tasks.Count(task => IsActive(task) && task.Status == WorkStatus.Blocked),
            tasks.Count(task => IsOverdue(task, instant)));

        var attention = tasks
            .Where(task => !task.IsHistorical)
            .Select(task => (Task: task, Reasons: Reasons(task, instant)))
            .Where(value => value.Reasons.Count > 0)
            .Select(value => new AttentionItem(value.Task, value.Reasons))
            .OrderByDescending(value => value.Reasons.Count)
            .ThenBy(value => value.Task.Title, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var members = BuildMembers(tasks, instant);
        var statuses = tasks
            .Where(task => !task.IsHistorical && !task.IsStateUnmapped)
            .GroupBy(task => task.Status?.ToString() ?? "Unmapped", StringComparer.OrdinalIgnoreCase)
            .Select(group => new DistributionItem(group.Key, group.Key, group.Count()))
            .OrderBy(value => value.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var projects = tasks
            .Where(task => !task.IsHistorical && !task.IsStateUnmapped)
            .GroupBy(task => task.ProjectId?.ToString() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(group => new DistributionItem(group.Key, group.First().ProjectName ?? "Unassigned", group.Count()))
            .OrderByDescending(value => value.Count)
            .ThenBy(value => value.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var recent = tasks
            .OrderByDescending(task => task.LastHumanUpdatedAt ?? DateTimeOffset.MinValue)
            .ThenByDescending(task => task.StableId, StringComparer.Ordinal)
            .Take(20)
            .ToArray();
        var meeting = BuildMeeting(tasks, instant);

        return new DashboardResult(
            effectiveFilter,
            metrics,
            attention,
            members,
            statuses,
            projects,
            recent,
            meeting,
            tasks);
    }

    public async Task<TaskPage> ListAsync(
        DashboardFilter? filter = null,
        int page = 1,
        int pageSize = 100,
        DateTimeOffset? now = null,
        CancellationToken cancellationToken = default)
    {
        if (page < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(page));
        }

        if (pageSize is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }

        var dashboard = await GetDashboardAsync(filter, now, cancellationToken).ConfigureAwait(false);
        var items = dashboard.Tasks
            .OrderBy(task => task.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(task => task.StableId, StringComparer.Ordinal)
            .ToArray();
        return new TaskPage(items.Skip((page - 1) * pageSize).Take(pageSize).ToArray(), items.Length, page, pageSize);
    }

    public async Task<IReadOnlyList<UnifiedTaskDto>> GetRecycleBinAsync(CancellationToken cancellationToken = default)
    {
        var rows = _store is IUnifiedTaskRecycleBinReadStore recycleStore
            ? await recycleStore.ReadRecycleBinAsync(cancellationToken).ConfigureAwait(false)
            : await _store.ReadAsync(cancellationToken).ConfigureAwait(false);
        return rows.Where(row => row.Source == TaskSource.Local && row.IsDeleted)
            .Select(row => ToDto(row, _clock()))
            .OrderByDescending(task => task.LastHumanUpdatedAt)
            .ToArray();
    }

    private static bool Matches(UnifiedTaskRow row, DashboardFilter filter)
    {
        if (!filter.IncludeHistorical && row.IsHistorical)
        {
            return false;
        }

        if (row.Source == TaskSource.Local && row.IsDeleted)
        {
            return false;
        }

        if (filter.Source is { } source && row.Source != source)
        {
            return false;
        }

        if (filter.ProjectId is { } projectId && row.ProjectId != projectId)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filter.OwnerId) &&
            !string.Equals(row.TestOwnerId, filter.OwnerId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (filter.Status is { } status && row.Status != status)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filter.TfsState))
        {
            var states = filter.TfsState.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (states.Length > 0 && !states.Any(s => string.Equals(row.TfsState, s, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        if (!string.IsNullOrWhiteSpace(filter.Tag) &&
            !row.Tags.Any(tag => string.Equals(tag, filter.Tag.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (filter.DateFrom is { } from && (row.PlannedEnd is null || row.PlannedEnd < from))
        {
            return false;
        }

        if (filter.DateTo is { } to && (row.PlannedStart is null || row.PlannedStart > to))
        {
            return false;
        }

        return true;
    }

    private static UnifiedTaskDto ToDto(UnifiedTaskRow row, DateTimeOffset now)
    {
        var active = IsActive(row);
        var overdue = IsOverdue(row, now);
        var stale = IsStale(row, now);
        var unassigned = string.IsNullOrWhiteSpace(row.TestOwnerId);
        var hasInactiveOwner = row.TestOwnerIsActive == false;
        return new UnifiedTaskDto
        {
            Source = row.Source,
            StableId = row.StableId,
            Title = row.Title,
            ProjectId = row.ProjectId,
            ProjectName = row.ProjectName,
            TestOwnerId = row.TestOwnerId,
            TestOwnerName = row.TestOwnerName,
            TestOwnerIsActive = row.TestOwnerIsActive,
            Status = row.Status,
            IsStateUnmapped = row.IsStateUnmapped || row.Status is null && row.Source == TaskSource.Tfs,
            Percent = row.PercentComplete,
            PlannedStart = row.PlannedStart,
            PlannedEnd = row.PlannedEnd,
            CompletedAt = row.CompletedAt,
            LastHumanUpdatedAt = row.LastHumanUpdatedAt ?? row.ChangedAt,
            Priority = row.Priority,
            Tags = row.Tags.ToArray(),
            Notes = row.Notes,
            BlockReason = row.BlockReason,
            TfsState = row.TfsState,
            IsHistorical = row.IsHistorical,
            TfsTestSummary = row.TfsTestSummary,
            RowVersion = Convert.ToBase64String(row.RowVersion ?? []),
            RiskFlags = new RiskFlagsDto(
                active && row.Status == WorkStatus.Blocked,
                overdue,
                active && unassigned,
                stale,
                row.IsStateUnmapped || row.Status is null && row.Source == TaskSource.Tfs,
                row.ProjectId is null,
                active && hasInactiveOwner),
        };
    }

    private static bool IsActive(UnifiedTaskDto task) =>
        !task.IsHistorical && !task.IsStateUnmapped && task.Status is not WorkStatus.Completed and not WorkStatus.Cancelled;

    private static bool IsActive(UnifiedTaskRow row) =>
        !row.IsHistorical && !row.IsDeleted && !row.IsStateUnmapped && row.Status is not WorkStatus.Completed and not WorkStatus.Cancelled;

    private static bool IsCompletedThisWeek(UnifiedTaskDto task, DateTimeOffset now) =>
        !task.IsHistorical && !task.IsStateUnmapped && task.Status == WorkStatus.Completed && task.CompletedAt is { } completed &&
        WeekWindow.ForShanghai(now).Contains(completed);

    private static bool IsOverdue(UnifiedTaskDto task, DateTimeOffset now) =>
        IsActive(task) && task.PlannedEnd is { } end && end < DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, ShanghaiZone).DateTime);

    private static bool IsOverdue(UnifiedTaskRow row, DateTimeOffset now) =>
        IsActive(row) && row.PlannedEnd is { } end && end < DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, ShanghaiZone).DateTime);

    private static bool IsStale(UnifiedTaskRow row, DateTimeOffset now) =>
        IsActive(row) && row.Status is (WorkStatus.InProgress or WorkStatus.Blocked) &&
        row.LastHumanUpdatedAt is { } updated && now - updated >= TimeSpan.FromDays(7);

    private static bool IsStale(UnifiedTaskDto task, DateTimeOffset now) =>
        IsActive(task) && task.Status is (WorkStatus.InProgress or WorkStatus.Blocked) &&
        task.LastHumanUpdatedAt is { } updated && now - updated >= TimeSpan.FromDays(7);

    private static IReadOnlyList<string> Reasons(UnifiedTaskDto task, DateTimeOffset now)
    {
        if (task.IsHistorical || task.Status is WorkStatus.Completed or WorkStatus.Cancelled)
        {
            return [];
        }

        var reasons = new List<string>();
        if (task.Status == WorkStatus.Blocked) reasons.Add("blocked");
        if (IsOverdue(task, now)) reasons.Add("overdue");
        if (string.IsNullOrWhiteSpace(task.TestOwnerId)) reasons.Add("unassigned");
        if (IsStale(task, now)) reasons.Add("stale7x24");
        if (task.IsStateUnmapped) reasons.Add("unmapped");
        return reasons;
    }

    private static IReadOnlyList<MemberSummary> BuildMembers(IReadOnlyList<UnifiedTaskDto> tasks, DateTimeOffset now)
    {
        return tasks.Where(task => !task.IsHistorical && !task.IsStateUnmapped)
            .GroupBy(task => task.TestOwnerId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(group => new MemberSummary(
                string.IsNullOrEmpty(group.Key) ? null : group.Key,
                group.First().TestOwnerName ?? (string.IsNullOrEmpty(group.Key) ? "Unassigned" : group.Key),
                group.Count(task => task.Status == WorkStatus.InProgress),
                group.Count(task => task.Status == WorkStatus.Blocked),
                group.Count(task => IsCompletedThisWeek(task, now)),
                group.Count(IsActive)))
            .OrderBy(member => member.OwnerName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<MeetingMemberView> BuildMeeting(IReadOnlyList<UnifiedTaskDto> tasks, DateTimeOffset now)
    {
        return tasks.Where(task => !task.IsHistorical && !task.IsStateUnmapped)
            .GroupBy(task => task.TestOwnerId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(group => new MeetingMemberView(
                string.IsNullOrEmpty(group.Key) ? null : group.Key,
                group.First().TestOwnerName ?? (string.IsNullOrEmpty(group.Key) ? "Unassigned" : group.Key),
                group.Where(task => task.Status == WorkStatus.InProgress).ToArray(),
                group.Where(task => IsCompletedThisWeek(task, now)).ToArray(),
                group.Where(task => task.Status is not WorkStatus.Completed and not WorkStatus.Cancelled &&
                                    task.PlannedStart is { } start && task.PlannedEnd is { } end &&
                                    IsInNextWeek(start, end, now)).ToArray(),
                group.Where(task => task.Status == WorkStatus.Blocked).ToArray(),
                group.Where(task => task.Status is not WorkStatus.Completed and not WorkStatus.Cancelled &&
                                    task.PlannedStart is null && task.PlannedEnd is null).ToArray()))
            .OrderBy(member => member.OwnerName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool IsInNextWeek(DateOnly start, DateOnly end, DateTimeOffset now)
    {
        var week = WeekWindow.ForShanghai(now);
        var nextStart = DateOnly.FromDateTime(week.EndExclusive.DateTime);
        var nextEnd = nextStart.AddDays(6);
        return start <= nextEnd && end >= nextStart;
    }

    private static readonly TimeZoneInfo ShanghaiZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Shanghai");
}
