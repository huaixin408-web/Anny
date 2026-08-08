using TestTracking.Application.Queries;
using TestTracking.Web.Sync;

namespace TestTracking.Web.Pages;

public sealed class IndexModel(IUnifiedTaskQuery query, ISyncRuntime sync) : DashboardPageModel(query)
{
    public SyncHealthView SyncHealth { get; private set; } = SyncHealthView.Disabled;
    public async Task OnGetAsync(CancellationToken token) { await LoadAsync(token); SyncHealth = await sync.GetHealthAsync(token); }
}
