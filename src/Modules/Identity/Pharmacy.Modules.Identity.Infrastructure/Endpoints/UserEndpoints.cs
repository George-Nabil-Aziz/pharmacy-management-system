using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

public sealed record AdminPasswordResetRequest(string? Mode);

public sealed record ReplaceRolesRequest(Guid[]? RoleIds);

public sealed record ReplaceBranchesRequest(BranchAssignment[]? Branches);

public sealed record SetScopeRequest(bool? AllBranches);

public sealed record DeactivateRequest(string? Reason);

/// <summary>/api/v1/users: administration of users (SPEC-01 §10).</summary>
public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var users = app.MapGroup("/api/v1/users");

        users.MapGet("", async ([AsParameters] UserFilter filter, int? page, int? pageSize, HttpContext http, UserDirectory directory, CancellationToken ct) =>
        {
            var result = await directory.ListAsync(http.Actor(), filter, page, pageSize, ct);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission("identity.users.read");

        users.MapGet("/{userId:guid}", async (Guid userId, HttpContext http, UserDirectory directory, CancellationToken ct) =>
            http.Reply(await directory.GetAsync(http.Actor(), userId, ct), u => u.ETag)).RequirePermission("identity.users.read");

        users.MapPatch("/{userId:guid}", async (Guid userId, ProfileUpdate request, HttpContext http, UserDirectory directory, CancellationToken ct) =>
            http.Reply(await directory.UpdateProfileAsync(http.Actor(), userId, request, http.IfMatch(), ct), u => u.ETag)).RequirePermission("identity.users.update");

        users.MapPut("/{userId:guid}/roles", async (Guid userId, ReplaceRolesRequest request, HttpContext http, UserAssignments assignments, CancellationToken ct) =>
            http.Reply(await assignments.ReplaceRolesAsync(http.Actor(), userId, request.RoleIds, http.IfMatch(), ct), u => u.ETag)).RequirePermission("identity.users.update");

        users.MapPut("/{userId:guid}/branches", async (Guid userId, ReplaceBranchesRequest request, HttpContext http, UserAssignments assignments, CancellationToken ct) =>
            http.Reply(await assignments.ReplaceBranchesAsync(http.Actor(), userId, request.Branches, http.IfMatch(), ct), u => u.ETag)).RequirePermission("org.branch-assignments.manage");

        users.MapPut("/{userId:guid}/scope", async (Guid userId, SetScopeRequest request, HttpContext http, UserAssignments assignments, CancellationToken ct) =>
            http.Reply(await assignments.SetScopeAsync(http.Actor(), userId, request.AllBranches, http.IfMatch(), ct), u => u.ETag)).RequirePermission("org.branch-assignments.manage");

        users.MapPost("/{userId:guid}/deactivate", async (Guid userId, DeactivateRequest request, HttpContext http, UserStatus status, CancellationToken ct) =>
            http.Reply(await status.DeactivateAsync(http.Actor(), userId, request.Reason, ct))).RequirePermission("identity.users.deactivate");

        users.MapPost("/{userId:guid}/reactivate", async (Guid userId, HttpContext http, UserStatus status, CancellationToken ct) =>
            http.Reply(await status.ReactivateAsync(http.Actor(), userId, ct))).RequirePermission("identity.users.deactivate");

        users.MapPost("", async (NewUser request, HttpContext http, UserCreation creation, CancellationToken ct) =>
            http.ReplyCreated(await creation.CreateAsync(http.Actor(), request, ct), u => $"/api/v1/users/{u.Id}")).RequirePermission("identity.users.create");

        users.MapPost("/{userId:guid}/password-reset", async (Guid userId, AdminPasswordResetRequest request, HttpContext http, PasswordResets resets, CancellationToken ct) =>
        {
            var result = await resets.ResetByAdministratorAsync(http.Actor(), userId, request.Mode, ct);
            return !result.IsSuccess ? http.Problem(result.Error!)
                : result.Value is null ? Results.Accepted(value: new { status = "accepted" })
                : Results.Ok(new { temporaryPassword = result.Value });
        }).RequirePermission("identity.users.reset-password");

        users.MapPost("/{userId:guid}/unlock", async (Guid userId, HttpContext http, UserStatus status, CancellationToken ct) =>
            http.Reply(await status.UnlockAsync(http.Actor(), userId, ct))).RequirePermission("identity.users.update");

        users.MapGet("/{userId:guid}/login-attempts", async (Guid userId, int? limit, string? cursor, HttpContext http, LoginHistory history, CancellationToken ct) =>
            http.Reply(await history.ListAsync(http.Actor(), userId, limit, cursor, ct))).RequirePermission("identity.users.read");

        // Active branches in the caller's scope (US-02-09-AC3).
        app.MapGet("/api/v1/me/branches", (HttpContext http) =>
            http.Actor().Branches.Select(b => new { b.Id, b.Code, b.Name, b.TimeZone, status = "Active", b.IsDefault })).RequireSignedIn();

        return app;
    }
}
