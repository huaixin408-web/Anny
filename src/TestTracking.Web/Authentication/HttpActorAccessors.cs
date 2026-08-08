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
            var id = principal?.FindFirstValue(ClaimTypes.NameIdentifier) ?? "system";
            var name = principal?.Identity?.Name ?? principal?.FindFirstValue(ClaimTypes.Name) ?? id;
            return new CurrentActor(id, name);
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
