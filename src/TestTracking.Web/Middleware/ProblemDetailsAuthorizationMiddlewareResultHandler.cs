using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using System.Text.Json;

namespace TestTracking.Web.Middleware;

/// <summary>Returns RFC 7807 payloads for policy challenges/forbids.</summary>
public sealed class ProblemDetailsAuthorizationMiddlewareResultHandler : IAuthorizationMiddlewareResultHandler
{
    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Succeeded)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (authorizeResult.Challenged)
        {
            // Let the active authentication handler emit its protocol-specific
            // challenge first (Negotiate adds WWW-Authenticate: Negotiate).
            // This calls the authentication service directly and does not route
            // back through this authorization result handler.
            await context.ChallengeAsync().ConfigureAwait(false);
            if (context.Response.HasStarted)
            {
                return;
            }

            await WriteProblemAsync(context, StatusCodes.Status401Unauthorized, "Unauthorized")
                .ConfigureAwait(false);
            return;
        }

        await WriteProblemAsync(context, StatusCodes.Status403Forbidden, "Forbidden").ConfigureAwait(false);
    }

    private static async Task WriteProblemAsync(HttpContext context, int status, string title)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json";
        var payload = JsonSerializer.Serialize(new
        {
            type = "about:blank",
            title,
            status,
            traceId = context.TraceIdentifier,
        });
        await context.Response.WriteAsync(payload).ConfigureAwait(false);
    }
}
