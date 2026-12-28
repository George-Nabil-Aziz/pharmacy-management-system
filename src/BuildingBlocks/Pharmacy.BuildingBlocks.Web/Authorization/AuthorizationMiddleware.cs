using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web.Logging;

namespace Pharmacy.BuildingBlocks.Web.Authorization;

/// <summary>
/// The single authorization check of the API (US-01-10, US-02-10). Order: signed in (401), session still valid (401),
/// password change pending (403), two-step sign-in still to be turned on (403), branch belongs to the organization (404), permission (403), branch in scope (403).
/// Default deny: an endpoint that declares nothing is refused.
/// </summary>
public sealed class AuthorizationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var endpoint = context.GetEndpoint();
        if (endpoint is null || endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            await next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true
            || !Guid.TryParse(context.User.FindFirst("sub")?.Value, out var userId)
            || !Guid.TryParse(context.User.FindFirst("sid")?.Value, out var sessionId))
        {
            await DenyAsync(context, new Error("IDENTITY.UNAUTHENTICATED", "Authentication is required.", ErrorKind.Unauthenticated));
            return;
        }

        // Resolved here so that anonymous endpoints (health checks) work without a database.
        var actor = await context.RequestServices.GetRequiredService<IActorLoader>().LoadAsync(userId, sessionId, context.RequestAborted);
        if (actor is null)
        {
            await DenyAsync(context, new Error("IDENTITY.SESSION_REVOKED", "The session has ended. Please sign in again.", ErrorKind.Unauthenticated));
            return;
        }

        context.Features.Set(ActionLogSubject.Of(actor, endpoint, context.Request.RouteValues));

        // Not an endpoint of ours but an answer of the routing itself, for example 405 for a method that a route does not have.
        if (endpoint is not RouteEndpoint)
        {
            await next(context);
            return;
        }

        var denial = Check(actor, endpoint.Metadata.GetMetadata<AccessPolicy>(), context.Request.RouteValues);
        if (denial is not null)
        {
            await DenyAsync(context, denial);
            return;
        }

        context.Features.Set(actor with { CorrelationId = context.TraceIdentifier });
        await next(context);
    }

    private static Error? Check(Actor actor, AccessPolicy? policy, RouteValueDictionary route)
    {
        if (actor.MustChangePassword && policy?.AllowedWhilePasswordChangeIsRequired != true)
        {
            return new Error("IDENTITY.PASSWORD_CHANGE_REQUIRED", "Change your password to continue.", ErrorKind.Forbidden);
        }

        // The password first: with both duties at once each would forbid the endpoint of the other, and nobody could get in any more.
        if (actor.MfaEnrollmentRequired && !actor.MustChangePassword && policy?.AllowedWhileMfaEnrollmentIsRequired != true)
        {
            return new Error("IDENTITY.MFA_ENROLLMENT_REQUIRED", "Turn on two-step sign-in to continue.", ErrorKind.Forbidden);
        }

        Guid? branchId = null;
        if (route.TryGetValue("branchId", out var value))
        {
            if (!Guid.TryParse(value?.ToString(), out var parsed) || !actor.OrganizationBranchIds.Contains(parsed))
            {
                return new Error("ORG.BRANCH_NOT_FOUND", "The branch was not found.", ErrorKind.NotFound);
            }

            branchId = parsed;
        }

        if (policy is null || (policy.Permission is not null && !actor.Can(policy.Permission)))
        {
            return new Error("IDENTITY.PERMISSION_DENIED", "You do not have permission to do this.", ErrorKind.Forbidden);
        }

        return branchId is not null && !actor.HasBranch(branchId.Value)
            ? new Error("IDENTITY.BRANCH_ACCESS_DENIED", "You do not have access to this branch.", ErrorKind.Forbidden)
            : null;
    }

    private static Task DenyAsync(HttpContext context, Error error)
    {
        if (error.Kind == ErrorKind.Unauthenticated)
        {
            context.Response.Headers.WWWAuthenticate = "Bearer";
        }

        return ProblemDetailsMapping.ToHttpResult(error, context).ExecuteAsync(context);
    }
}
