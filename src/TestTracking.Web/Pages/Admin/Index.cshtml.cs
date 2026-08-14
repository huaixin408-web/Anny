using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc;
using TestTracking.Web.Sync;
namespace TestTracking.Web.Pages.Admin;
public sealed class IndexModel(ISyncRuntime runtime, SyncSourceStore sourceStore) : PageModel
{
    public SyncHealthView Health { get; private set; } = SyncHealthView.Disabled;
    public IReadOnlyList<SyncSource> Sources => sourceStore.Sources;
    [TempData] public string? Message { get; set; }
    [BindProperty] public string? NewSourceName { get; set; }
    [BindProperty] public string? NewSourceUrl { get; set; }
    public async Task OnGetAsync(CancellationToken token) => Health = await runtime.GetHealthAsync(token);
    public async Task<IActionResult> OnPostRetryAsync(CancellationToken token)
    {
        var result = await runtime.RetryAsync(token);
        Message = result is null ? "TFS 同步尚未启用。" : $"重试已完成，状态：{result.Status}。";
        return RedirectToPage();
    }
    public async Task<IActionResult> OnPostAddSourceAsync(CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(NewSourceName) || string.IsNullOrWhiteSpace(NewSourceUrl))
        {
            Message = "请输入项目名称和查询文件夹ID。";
            return RedirectToPage();
        }
        sourceStore.Add(new SyncSource(NewSourceName.Trim(), NewSourceUrl.Trim(), NewSourceUrl.Trim()));
        // Trigger sync after adding
        if (runtime is InMemorySyncRuntime memRuntime)
        {
            await memRuntime.SyncAllSourcesAsync(token);
        }
        Message = $"已添加项目 {NewSourceName} 并完成同步。";
        return RedirectToPage();
    }
    public IActionResult OnPostRemoveSource(string name)
    {
        sourceStore.Remove(name);
        Message = $"已移除项目 {name}。";
        return RedirectToPage();
    }
}
