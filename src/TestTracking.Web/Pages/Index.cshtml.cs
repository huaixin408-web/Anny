using TestTracking.Application.Queries;

namespace TestTracking.Web.Pages;

public sealed class IndexModel(IUnifiedTaskQuery query) : DashboardPageModel(query)
{
    public Task OnGetAsync(CancellationToken token) => LoadAsync(token);
}
