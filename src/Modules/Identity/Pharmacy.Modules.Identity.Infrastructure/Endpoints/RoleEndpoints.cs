using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

/// <summary>Permission catalog and roles (US-01-08). Creating custom roles is a later story (US-01-09).</summary>
public static class RoleEndpoints
{
    private static readonly Error NotFound = new("IDENTITY.ROLE_NOT_FOUND", "The role was not found.", ErrorKind.NotFound);
    private static readonly Error Immutable = new("IDENTITY.SYSTEM_ROLE_IMMUTABLE", "System roles cannot be changed or deleted.", ErrorKind.Conflict);

    public static IEndpointRouteBuilder MapRoleEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/permissions", () => PermissionCatalog.OrganizationPermissions.GroupBy(p => p.Module).Select(g => new
        {
            module = g.Key,
            permissions = g.Select(p => new { code = p.Code, module = p.Module, nameEn = p.NameEn, nameAr = p.NameAr, descriptionEn = p.DescriptionEn, descriptionAr = p.DescriptionAr, isOverrideEligible = p.IsOverrideEligible }),
        })).RequirePermission("identity.roles.read");

        app.MapGet("/api/v1/roles", async (HttpContext http, Db db, CancellationToken ct) =>
        {
            await using var s = await db.OpenAsync(ct);
            return (await RoleStore.ListAsync(s, http.Actor().OrganizationId)).Select(r => new { r.Id, r.SystemCode, r.NameEn, r.NameAr, r.IsSystem });
        }).RequirePermission("identity.roles.read");

        app.MapGet("/api/v1/roles/{roleId:guid}", async (Guid roleId, HttpContext http, Db db, CancellationToken ct) =>
        {
            await using var s = await db.OpenAsync(ct);
            var role = await RoleStore.FindAsync(s, http.Actor().OrganizationId, roleId);
            return role is null
                ? ProblemDetailsMapping.ToHttpResult(NotFound, http)
                : Results.Ok(new { role.Id, role.SystemCode, role.NameEn, role.NameAr, role.IsSystem, permissions = role.Permissions.Order(StringComparer.Ordinal) });
        }).RequirePermission("identity.roles.read");

        app.MapMethods("/api/v1/roles/{roleId:guid}", ["PUT"], RefuseChangeAsync).RequirePermission("identity.roles.manage");
        app.MapMethods("/api/v1/roles/{roleId:guid}", ["DELETE"], RefuseChangeAsync).RequirePermission("identity.roles.manage");
        return app;
    }

    private static async Task<IResult> RefuseChangeAsync(Guid roleId, HttpContext http, Db db, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        var role = await RoleStore.FindAsync(s, http.Actor().OrganizationId, roleId);
        return ProblemDetailsMapping.ToHttpResult(role is null ? NotFound : Immutable, http);
    }
}
