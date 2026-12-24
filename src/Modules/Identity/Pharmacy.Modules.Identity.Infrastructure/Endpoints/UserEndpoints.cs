using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

public sealed record AdminPasswordResetRequest(string? Mode);

/// <summary>/api/v1/users: administration of users (SPEC-01 §10).</summary>
public static class UserEndpoints
{
    public static IEndpointRouteBuilder MapUserEndpoints(this IEndpointRouteBuilder app)
    {
        var users = app.MapGroup("/api/v1/users");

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

        return app;
    }
}
