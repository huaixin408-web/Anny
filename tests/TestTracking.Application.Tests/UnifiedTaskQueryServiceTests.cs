using TestTracking.Application.Queries;
using TestTracking.Domain;

namespace TestTracking.Application.Tests;

public sealed class UnifiedTaskQueryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 6, 10, 0, 0, TimeSpan.FromHours(8));
    private static readonly Guid Project = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Fact]
    public async Task Metrics_and_attention_use_one_filtered_task_set()
    {
        var rows = new[]
        {
            new UnifiedTaskRow
            {
                Source = TaskSource.Local, StableId = "local-1", Title = "Blocked", ProjectId = Project,
                Status = WorkStatus.Blocked, TestOwnerId = "u1", PlannedEnd = new DateOnly(2026, 8, 5),
                LastHumanUpdatedAt = Now.AddDays(-8), BlockReason = "dependency",
            },
            new UnifiedTaskRow
            {
                Source = TaskSource.Tfs, StableId = "tfs-1", Title = "Unmapped", ProjectId = Project,
                Status = null, IsStateUnmapped = true, ChangedAt = Now,
            },
            new UnifiedTaskRow
            {
                Source = TaskSource.Local, StableId = "old", Title = "Historical", ProjectId = Project,
                Status = WorkStatus.Completed, IsHistorical = true, CompletedAt = Now,
            },
        };
        var service = new UnifiedTaskQueryService(new InMemoryUnifiedTaskReadStore(rows));

        var dashboard = await service.GetDashboardAsync(new DashboardFilter { ProjectId = Project }, Now);

        Assert.Equal(2, dashboard.Tasks.Count);
        Assert.Equal(2, dashboard.Metrics.Active);
        Assert.Equal(1, dashboard.Metrics.Blocked);
        Assert.Contains(dashboard.Attention, item => item.Task.StableId == "local-1" && item.Reasons.Contains("blocked"));
        Assert.Contains(dashboard.Attention, item => item.Task.StableId == "tfs-1" && item.Reasons.Contains("unmapped"));
    }

    [Fact]
    public async Task Historical_rows_are_available_only_when_explicitly_requested()
    {
        var row = new UnifiedTaskRow
        {
            Source = TaskSource.Tfs, StableId = "old", Title = "Historical", ProjectId = Project,
            Status = WorkStatus.Completed, IsHistorical = true, CompletedAt = Now,
        };
        var service = new UnifiedTaskQueryService(new InMemoryUnifiedTaskReadStore([row]));

        Assert.Empty((await service.ListAsync(now: Now)).Items);
        Assert.Single((await service.ListAsync(new DashboardFilter { IncludeHistorical = true }, now: Now)).Items);
    }

    [Fact]
    public async Task Asia_week_completion_boundary_is_monday_to_sunday()
    {
        var monday = new DateTimeOffset(2026, 8, 3, 0, 0, 0, TimeSpan.FromHours(8));
        var rows = new[]
        {
            new UnifiedTaskRow { Source = TaskSource.Tfs, StableId = "inside", Title = "Inside", Status = WorkStatus.Completed, CompletedAt = monday },
            new UnifiedTaskRow { Source = TaskSource.Tfs, StableId = "outside", Title = "Outside", Status = WorkStatus.Completed, CompletedAt = monday.AddDays(-1) },
        };
        var dashboard = await new UnifiedTaskQueryService(new InMemoryUnifiedTaskReadStore(rows)).GetDashboardAsync(now: monday.AddDays(2));

        Assert.Equal(1, dashboard.Metrics.CompletedThisWeek);
    }

    [Fact]
    public async Task Attention_deduplicates_one_task_and_keeps_all_reasons()
    {
        var row = new UnifiedTaskRow
        {
            Source = TaskSource.Local,
            StableId = "risk",
            Title = "Risk",
            Status = WorkStatus.Blocked,
            PlannedEnd = new DateOnly(2026, 8, 1),
            LastHumanUpdatedAt = Now.AddDays(-8),
        };

        var dashboard = await new UnifiedTaskQueryService(new InMemoryUnifiedTaskReadStore([row])).GetDashboardAsync(now: Now);

        var item = Assert.Single(dashboard.Attention);
        Assert.Equal(4, item.Reasons.Count);
        Assert.Equal(item.Reasons.Count, item.Reasons.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Meeting_groups_next_week_and_unscheduled_tasks_by_member()
    {
        var nextWeek = WeekWindow.ForShanghai(Now).EndExclusive.DateTime.Date.AddDays(1);
        var rows = new[]
        {
            new UnifiedTaskRow { Source = TaskSource.Local, StableId = "next", Title = "Next", TestOwnerId = "u1", TestOwnerName = "One", Status = WorkStatus.InProgress, PlannedStart = DateOnly.FromDateTime(nextWeek), PlannedEnd = DateOnly.FromDateTime(nextWeek.AddDays(1)) },
            new UnifiedTaskRow { Source = TaskSource.Local, StableId = "unscheduled", Title = "Unscheduled", TestOwnerId = "u1", TestOwnerName = "One", Status = WorkStatus.NotStarted },
        };

        var member = Assert.Single((await new UnifiedTaskQueryService(new InMemoryUnifiedTaskReadStore(rows)).GetDashboardAsync(now: Now)).Meeting);

        Assert.Equal("u1", member.OwnerId);
        Assert.Contains(member.NextWeek, task => task.StableId == "next");
        Assert.Contains(member.Unscheduled, task => task.StableId == "unscheduled");
    }

    [Fact]
    public async Task A_filter_is_shared_by_metrics_attention_members_distributions_recent_meeting_and_list()
    {
        var selected = new UnifiedTaskRow { Source = TaskSource.Local, StableId = "selected", Title = "Selected", ProjectId = Project, TestOwnerId = "u1", Status = WorkStatus.InProgress };
        var excluded = new UnifiedTaskRow { Source = TaskSource.Local, StableId = "excluded", Title = "Excluded", ProjectId = Guid.NewGuid(), TestOwnerId = "u2", Status = WorkStatus.Blocked };
        var service = new UnifiedTaskQueryService(new InMemoryUnifiedTaskReadStore([selected, excluded]));
        var dashboard = await service.GetDashboardAsync(new DashboardFilter { ProjectId = Project, OwnerId = "u1" }, Now);

        Assert.Single(dashboard.Tasks);
        Assert.Equal(1, dashboard.Metrics.Active);
        Assert.Single(dashboard.Members);
        Assert.Single(dashboard.StatusDistribution);
        Assert.Single(dashboard.ProjectDistribution);
        Assert.Single(dashboard.Recent);
        Assert.Single(dashboard.Meeting);
        Assert.Single((await service.ListAsync(new DashboardFilter { ProjectId = Project, OwnerId = "u1" }, now: Now)).Items);
    }
}
