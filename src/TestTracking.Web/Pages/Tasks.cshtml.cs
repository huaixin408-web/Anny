using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using TestTracking.Application.Commands;
using TestTracking.Application.Queries;
using TestTracking.Domain;
using TestTracking.Web.Sync;

namespace TestTracking.Web.Pages;

public sealed class TasksModel : DashboardPageModel
{
    private readonly IUnifiedTaskQuery _query;
    private readonly LocalTaskCommandService _commands;
    private readonly KanbanStore _kanbanStore;
    private readonly TaskFieldStore _fieldStore;
    public TasksModel(IUnifiedTaskQuery query, LocalTaskCommandService commands, KanbanStore kanbanStore, TaskFieldStore fieldStore) : base(query) { _query = query; _commands = commands; _kanbanStore = kanbanStore; _fieldStore = fieldStore; }
    public TaskPage Tasks { get; private set; } = new([], 0, 1, 20);
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;
    [BindProperty] public TaskForm Create { get; set; } = new();
    [BindProperty] public TaskForm Edit { get; set; } = new();
    [TempData] public string? Flash { get; set; }
    public string? FormError { get; private set; }
    public KanbanStore Kanban => _kanbanStore;
    public TaskFieldStore Fields => _fieldStore;

    public async Task OnGetAsync(CancellationToken token) => await LoadPageAsync(token);

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken token)
    {
        if (!ValidateForm(Create, requireVersion: false)) { await LoadPageAsync(token); return Page(); }
        try
        {
            await _commands.CreateAsync(new CreateLocalTaskRequest(Create.Title!, Create.OwnerId, Create.ProjectId,
                Tags: ParseTags(Create.Tags), Notes: Create.Notes, Priority: Create.Priority,
                PlannedStart: Create.PlannedStart, PlannedEnd: Create.PlannedEnd,
                Percent: Create.Percent, Status: Create.Status, BlockReason: Create.BlockReason), cancellationToken: token);
            Flash = "补充任务已创建。";
            return RedirectToPage();
        }
        catch (Exception ex) when (ex is InvalidCommandException or ArgumentException or InvalidOperationException)
        { FormError = ex.Message; await LoadPageAsync(token); return Page(); }
    }

    public async Task<IActionResult> OnPostUpdateAsync(CancellationToken token)
    {
        if (!ValidateForm(Edit, requireVersion: true)) { await LoadPageAsync(token); return Page(); }
        try
        {
            await _commands.UpdateAsync(Edit.Id, new UpdateLocalTaskRequest(Edit.RowVersion!, Edit.Title,
                Edit.OwnerId, Edit.ProjectId, ParseTags(Edit.Tags), Edit.Notes, Edit.Priority,
                Edit.PlannedStart, Edit.PlannedEnd, Edit.Percent, Edit.Status, Edit.BlockReason,
                Edit.ReuseBlockReason), token);
            Flash = "任务已更新。";
            return RedirectToPage();
        }
        catch (ApplicationConcurrencyException)
        { FormError = "保存失败：该任务已被其他成员更新，请刷新页面后重试。"; await LoadPageAsync(token); return Page(); }
        catch (Exception ex) when (ex is InvalidCommandException or ArgumentException or InvalidOperationException)
        { FormError = ex.Message; await LoadPageAsync(token); return Page(); }
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, string rowVersion, CancellationToken token)
    {
        try { await _commands.SoftDeleteAsync(id, rowVersion, cancellationToken: token); Flash = "任务已移入回收站。"; }
        catch (ApplicationConcurrencyException) { Flash = "删除失败：任务已被其他成员修改，请刷新后重试。"; }
        return RedirectToPage();
    }

    public IActionResult OnPostKanban(string taskId, string kanbanValue)
    {
        _kanbanStore.Set(taskId, kanbanValue);
        return RedirectToPage();
    }

    public IActionResult OnPostRequirement(string taskId, string value)
    {
        _fieldStore.SetRequirement(taskId, value);
        return RedirectToPage();
    }

    public IActionResult OnPostDeveloper(string taskId, string value)
    {
        _fieldStore.SetDeveloper(taskId, value);
        return RedirectToPage();
    }

    public IActionResult OnPostNotes(string taskId, string value)
    {
        _fieldStore.SetNotes(taskId, value);
        return RedirectToPage();
    }

    private async Task LoadPageAsync(CancellationToken token)
    {
        await LoadAsync(token);
        Tasks = await _query.ListAsync(Filter(), Math.Max(1, PageNumber), 20, cancellationToken: token);
        ViewData["Projects"] = Projects;
    }

    private static IReadOnlyCollection<string>? ParseTags(string? value) => string.IsNullOrWhiteSpace(value)
        ? [] : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private bool ValidateForm(TaskForm form, bool requireVersion)
    {
        if (string.IsNullOrWhiteSpace(form.Title)) ModelState.AddModelError("Title", "标题为必填项。");
        if (form.ProjectId is null) ModelState.AddModelError("ProjectId", "项目为必填项。");
        if (requireVersion && string.IsNullOrWhiteSpace(form.RowVersion)) ModelState.AddModelError("RowVersion", "页面数据已失效，请刷新后重试。");
        if (form.Percent is < 0 or > 100) ModelState.AddModelError("Percent", "完成百分比必须为 0 到 100。");
        return ModelState.IsValid;
    }

    public sealed class TaskForm
    {
        public Guid Id { get; set; }
        public string? RowVersion { get; set; }
        [StringLength(200)] public string? Title { get; set; }
        [StringLength(200)] public string? OwnerId { get; set; }
        public Guid? ProjectId { get; set; }
        public WorkStatus Status { get; set; } = WorkStatus.NotStarted;
        [Range(0, 100)] public int Percent { get; set; }
        public int? Priority { get; set; }
        public DateOnly? PlannedStart { get; set; }
        public DateOnly? PlannedEnd { get; set; }
        [StringLength(1000)] public string? Tags { get; set; }
        [StringLength(2000)] public string? Notes { get; set; }
        [StringLength(2000)] public string? BlockReason { get; set; }
        public bool ReuseBlockReason { get; set; }
    }
}
