using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.BuildingBlocks.Web.Authorization;

/// <summary>What an endpoint requires. An endpoint without this metadata (and not anonymous) is denied to everyone.</summary>
/// <param name="Permission">Permission code, or null when any signed-in user may call the endpoint.</param>
/// <param name="AllowedWhilePasswordChangeIsRequired">True for the few endpoints a user with a temporary password needs.</param>
/// <param name="AllowedWhileMfaEnrollmentIsRequired">True for what somebody needs who still has to turn on two-step sign-in.</param>
public sealed record AccessPolicy(string? Permission, bool AllowedWhilePasswordChangeIsRequired = false, bool AllowedWhileMfaEnrollmentIsRequired = false);

public static class AccessPolicyExtensions
{
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, string permission)
        where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new AccessPolicy(permission));

    public static TBuilder RequireSignedIn<TBuilder>(this TBuilder builder, bool allowedWhilePasswordChangeIsRequired = false, bool allowedWhileMfaEnrollmentIsRequired = false)
        where TBuilder : IEndpointConventionBuilder
        => builder.WithMetadata(new AccessPolicy(null, allowedWhilePasswordChangeIsRequired, allowedWhileMfaEnrollmentIsRequired));

    /// <summary>The user of the current request; available in every endpoint that is not anonymous.</summary>
    public static Actor Actor(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<Actor>() ?? throw new InvalidOperationException("No signed-in user on this request.");
    }
}
