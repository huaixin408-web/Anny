using Microsoft.AspNetCore.Authorization;

namespace TestTracking.Web.Authentication;

/// <summary>
/// Requires membership in a configured Windows/role group.  Using a requirement
/// rather than copying role checks into controllers keeps the same policy usable
/// for Negotiate's WindowsPrincipal and the development header scheme.
/// </summary>
public sealed record AccessGroupRequirement(string Group) : IAuthorizationRequirement;

public sealed class AccessGroupAuthorizationHandler : AuthorizationHandler<AccessGroupRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AccessGroupRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated == true && context.User.IsInRole(requirement.Group))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
