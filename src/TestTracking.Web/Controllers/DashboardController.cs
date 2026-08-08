using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TestTracking.Application.Queries;
using TestTracking.Web;

namespace TestTracking.Web.Controllers;

[ApiController]
[Route("api/dashboard")]
[Authorize(Policy = AuthorizationPolicies.Member)]
public sealed class DashboardController : ControllerBase
{
    private readonly IUnifiedTaskQuery _query;

    public DashboardController(IUnifiedTaskQuery query)
    {
        _query = query;
    }

    [HttpGet]
    public async Task<ActionResult<DashboardResult>> Get([FromQuery] DashboardFilter filter, CancellationToken cancellationToken)
    {
        return Ok(await _query.GetDashboardAsync(filter, cancellationToken: cancellationToken).ConfigureAwait(false));
    }
}
