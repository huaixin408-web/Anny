using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace TestTracking.Web.Authentication;

/// <summary>
/// Development/test authentication hook. Production deployments must replace this
/// scheme with Windows authentication; an absent header always results in 401.
/// </summary>
public sealed class HeaderAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;

#pragma warning disable CS0618 // ASP.NET Core 8 retains this constructor for custom handlers.
    public HeaderAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        ISystemClock clock,
        IHostEnvironment environment,
        IConfiguration configuration)
        : base(options, logger, encoder, clock)
    {
        _environment = environment;
        _configuration = configuration;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!_environment.IsDevelopment() && !string.Equals(_environment.EnvironmentName, "Testing", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var userId = Request.Headers["X-Test-User"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(userId) && _environment.IsDevelopment() &&
            _configuration.GetValue<bool>("DemoAuthentication:AutoSignIn"))
        {
            userId = "demo-admin";
            Request.Headers["X-Test-DisplayName"] = "演示管理员";
            Request.Headers["X-Test-Role"] = "TestTracking.Access,TestTracking.Admin";
        }
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.Trim()),
            new(ClaimTypes.Name, Request.Headers["X-Test-DisplayName"].FirstOrDefault() ?? userId.Trim()),
        };
        foreach (var role in Request.Headers["X-Test-Role"].SelectMany(value => (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }

        var schemeName = Scheme.Name ?? "TestTrackingHeader";
        var identity = new ClaimsIdentity(claims, schemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), schemeName)));
    }
#pragma warning restore CS0618
}
