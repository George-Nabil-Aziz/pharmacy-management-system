using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

/// <summary>Permission catalog, system roles (US-01-08) and custom roles (US-01-09).</summary>
public static class RoleEndpoints
{
    private const string Path = "/api/v1/roles";
    private const string Manage = "identity.roles.manage";

    public static IEndpointRouteBuilder MapRoleEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/permissions", () => PermissionCatalog.OrganizationPermissions.GroupBy(p => p.Module).Select(g => new
        {
            module = g.Key,
            permissions = g.Select(p => new { code = p.Code, module = p.Module, nameEn = p.NameEn, nameAr = p.NameAr, descriptionEn = p.DescriptionEn, descriptionAr = p.DescriptionAr, isOverrideEligible = p.IsOverrideEligible }),
        })).RequirePermission("identity.roles.read");

        app.MapGet(Path, async (HttpContext http, Db db, CancellationToken ct) =>
        {
            await using var s = await db.OpenAsync(ct);
            return (await RoleStore.ListAsync(s, http.Actor().OrganizationId)).Select(r => new { r.Id, r.SystemCode, r.NameEn, r.NameAr, r.IsSystem, r.Description, r.UserCount });
        }).RequirePermission("identity.roles.read");

        app.MapGet(Path + "/{roleId:guid}", async (Guid roleId, HttpContext http, Db db, CancellationToken ct) =>
        {
            await using var s = await db.OpenAsync(ct);
            var role = await RoleStore.FindAsync(s, http.Actor().OrganizationId, roleId);
            return role is null ? http.Problem(UserAccess.RoleNotFound) : Reply(http, Result<RoleRow>.Success(role));
        }).RequirePermission("identity.roles.read");

        app.MapPost(Path, async (RoleInput input, HttpContext http, CustomRoles roles, CancellationToken ct)
            => Reply(http, await roles.CreateAsync(http.Actor(), input, ct), created: true)).RequirePermission(Manage);

        app.MapPost(Path + "/{roleId:guid}/clone", async (Guid roleId, RoleCloneInput input, HttpContext http, CustomRoles roles, CancellationToken ct)
            => Reply(http, await roles.CloneAsync(http.Actor(), roleId, input, ct), created: true)).RequirePermission(Manage);

        app.MapPut(Path + "/{roleId:guid}", async (Guid roleId, RoleInput input, HttpContext http, CustomRoles roles, CancellationToken ct)
            => Reply(http, await roles.UpdateAsync(http.Actor(), roleId, input, http.IfMatch(), ct))).RequirePermission(Manage);

        app.MapDelete(Path + "/{roleId:guid}", async (Guid roleId, HttpContext http, CustomRoles roles, CancellationToken ct)
            => http.Reply(await roles.DeleteAsync(http.Actor(), roleId, http.IfMatch(), ct))).RequirePermission(Manage);
        return app;
    }

    private static IResult Reply(HttpContext http, Result<RoleRow> result, bool created = false)
    {
        if (!result.IsSuccess)
        {
            return http.Problem(result.Error!);
        }

        var role = result.Value!;
        http.Response.Headers.ETag = role.ETag;
        var body = new
        {
            role.Id, role.SystemCode, role.NameEn, role.NameAr, role.IsSystem, role.Description, role.ClonedFromRoleId, role.UserCount,
            maxDiscountPercent = role.IsSystem ? (decimal?)null : role.MaxDiscountPercent,
            permissions = role.Permissions.Order(StringComparer.Ordinal),
        };
        return created ? Results.Created($"{Path}/{role.Id}", body) : Results.Ok(body);
    }
}
