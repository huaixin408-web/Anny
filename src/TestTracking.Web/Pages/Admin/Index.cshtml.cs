using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc;
using TestTracking.Web.Sync;
namespace TestTracking.Web.Pages.Admin;
public sealed class IndexModel(ISyncRuntime runtime) : PageModel
{
    public SyncHealthView Health { get; private set; } = SyncHealthView.Disabled;
    [TempData] public string? Message { get; set; }
    public async Task OnGetAsync(CancellationToken token) => Health = await runtime.GetHealthAsync(token);
    public async Task<IActionResult> OnPostRetryAsync(CancellationToken token)
    {
        var result = await runtime.RetryAsync(token);
        Message = result is null ? "TFS 同步尚未启用。" : $"重试已完成，状态：{result.Status}。";
        return RedirectToPage();
    }
}
