using System.Security.Claims;
using TestTracking.Infrastructure.Persistence;

namespace TestTracking.Web.Authentication;

public sealed class HttpCurrentActorAccessor : ICurrentActorAccessor
{
    private readonly IHttpContextAccessor _http;

    public HttpCurrentActorAccessor(IHttpContextAccessor http) => _http = http;

    public CurrentActor Current
    {
        get
        {
            var principal = _http.HttpContext?.User;
            var id = principal?.FindFirstValue(ClaimTypes.PrimarySid) ??
                     principal?.FindFirstValue(ClaimTypes.Sid) ??
                     principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            var name = principal?.Identity?.Name ?? principal?.FindFirstValue(ClaimTypes.Name);
            if (principal?.Identity?.IsAuthenticated == true)
            {
                // Windows identities normally expose PrimarySid/Sid.  A custom
                // principal may not, so use its explicit Windows name as a
                // visible fallback rather than silently auditing as `system`.
                var fallback = string.IsNullOrWhiteSpace(name) ? "unknown-authenticated-user" : name;
                return new CurrentActor(id ?? fallback, fallback, IsFallback: id is null);
            }

            return new CurrentActor(id ?? "system", name ?? id ?? "system");
        }
    }
}

public sealed class HttpRequestContextAccessor : IRequestContextAccessor
{
    private readonly IHttpContextAccessor _http;

    public HttpRequestContextAccessor(IHttpContextAccessor http) => _http = http;

    public string RequestId => _http.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

public sealed class SystemTimeProvider : ITimeProvider
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
