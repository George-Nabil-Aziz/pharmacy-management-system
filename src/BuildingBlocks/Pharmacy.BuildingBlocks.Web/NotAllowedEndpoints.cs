using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.BuildingBlocks.Web;

public static class NotAllowedEndpoints
{
    /// <summary>
    /// Answers 405 for methods that a specification rules out, for example deleting a medical record. Without such a route the
    /// default-deny answer would be 403.
    /// </summary>
    public static void MapNotAllowed(this IEndpointRouteBuilder app, string pattern, string permission, params string[] methods)
        => app.MapMethods(pattern, methods, () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed)).RequirePermission(permission);
}
