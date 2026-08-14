using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TestTracking.Application.Queries;
using TestTracking.Domain;

namespace TestTracking.Web.Pages;

public abstract class DashboardPageModel : PageModel
{
    private readonly IUnifiedTaskQuery _query;
    protected DashboardPageModel(IUnifiedTaskQuery query) => _query = query;

    [BindProperty(SupportsGet = true)] public DateOnly? DateFrom { get; set; }
    [BindProperty(SupportsGet = true)] public DateOnly? DateTo { get; set; }
    [BindProperty(SupportsGet = true)] public Guid? ProjectId { get; set; }
    [BindProperty(SupportsGet = true)] public string? OwnerId { get; set; }
    [BindProperty(SupportsGet = true)] public WorkStatus? Status { get; set; }
    [BindProperty(SupportsGet = true)] public string? TfsStateFilter { get; set; }
    [BindProperty(SupportsGet = true)] public TaskSource? Source { get; set; }
    [BindProperty(SupportsGet = true)] public string? Tag { get; set; }
    public DashboardResult Dashboard { get; private set; } = null!;
    public IReadOnlyList<DistributionItem> Projects { get; private set; } = [];
    public IReadOnlyList<MemberSummary> Owners { get; private set; } = [];

    protected async Task LoadAsync(CancellationToken token)
    {
        Dashboard = await _query.GetDashboardAsync(Filter(), cancellationToken: token);
        var unfiltered = await _query.GetDashboardAsync(cancellationToken: token);
        Projects = unfiltered.Tasks.Where(task => task.ProjectId is not null)
            .GroupBy(task => task.ProjectId)
            .Select(group => new DistributionItem(group.Key!.Value.ToString("D"), group.First().ProjectName ?? group.Key.Value.ToString("D"), group.Count()))
            .OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Owners = unfiltered.Tasks.Where(task => !string.IsNullOrWhiteSpace(task.TestOwnerId))
            .GroupBy(task => task.TestOwnerId, StringComparer.OrdinalIgnoreCase)
            .Select(group => new MemberSummary(group.Key, group.First().TestOwnerName ?? group.Key!, 0, 0, 0, 0))
            .OrderBy(item => item.OwnerName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    protected DashboardFilter Filter() => new()
    {
        DateFrom = DateFrom, DateTo = DateTo, ProjectId = ProjectId, OwnerId = OwnerId,
        Status = Status, Source = Source, Tag = Tag,
        TfsState = TfsStateFilter,
    };

    public string StatusText(WorkStatus? status) => status switch
    {
        WorkStatus.NotStarted => "待开始", WorkStatus.InProgress => "进行中",
        WorkStatus.Blocked => "阻塞", WorkStatus.Completed => "已完成",
        WorkStatus.Cancelled => "已取消", _ => "状态待处理",
    };

    public static string SourceText(TaskSource source) => source == TaskSource.Tfs ? "TFS" : "补充任务";
    public static string DateText(DateOnly? date) => date?.ToString("yyyy-MM-dd") ?? "未排期";

    public static readonly string[] CardStates = ["已建议", "活动", "已分析", "已设计", "已开发", "已测试", "已关闭", "已取消"];

    public static string KanbanText(string? tfsState) => tfsState switch
    {
        "已建议" => "Backlog",
        "活动" or "已分析" => "分析中",
        "已设计" or "已开发" => "实现中",
        "已测试" => "验证中",
        "已关闭" or "已取消" => "下板",
        _ => "Backlog",
    };

    public static int CardStateOrder(string? tfsState) => tfsState switch
    {
        "已测试" => 90,
        "已关闭" => 91,
        "已取消" => 92,
        _ => 0,
    };
}
