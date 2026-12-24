using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record SessionRow(Guid Id, string DeviceLabel, string? IpAddress, DateTime CreatedAt, DateTime LastActivityAt, bool IsCurrent);

/// <summary>Seeing and ending sessions: one's own, or those of a user the actor manages (US-01-16).</summary>
public sealed class SessionManagement(Db db, TimeProvider clock)
{
    private static readonly Error NotFound = new("IDENTITY.SESSION_NOT_FOUND", "The session was not found.", ErrorKind.NotFound);

    public async Task<Result<List<SessionRow>>> ListAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var s = await db.OpenAsync(cancellationToken);
        var user = UserAccess.CheckManaged(actor, await UserAccess.FindAsync(s, actor.OrganizationId, userId, now), allowSelf: true);
        if (!user.IsSuccess)
        {
            return Result<List<SessionRow>>.Failure(user.Error!);
        }

        // A session that can no longer be refreshed is over, although nothing has marked it yet.
        return Result<List<SessionRow>>.Success(await s.QueryAsync("""
            SELECT id, user_agent, ip_address, created_at, last_activity_at FROM identity.sessions
            WHERE user_id = @u AND revoked_at IS NULL AND last_activity_at >= @idle AND created_at >= @oldest
            ORDER BY last_activity_at DESC, id DESC
            """, r => new SessionRow(r.GetGuid(0), DeviceLabel.From(r.Get<string>("user_agent")), r.Get<string>("ip_address"), r.GetDateTime(3), r.GetDateTime(4), r.GetGuid(0) == actor.SessionId),
            ("u", userId), ("idle", now - AuthService.RefreshSlidingLifetime), ("oldest", now - AuthService.RefreshAbsoluteLifetime)));
    }

    /// <summary>Ends one session. An already ended one is a success without any effect.</summary>
    public Task<Result> RevokeAsync(Actor actor, Guid userId, Guid sessionId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var user = await UserAccess.LockManagedAsync(s, actor, userId, now, allowSelf: true);
            if (!user.IsSuccess)
            {
                return user;
            }

            if (await s.ScalarAsync<int>("SELECT 1 FROM identity.sessions WHERE id = @id AND user_id = @u", ("id", sessionId), ("u", userId)) == 0)
            {
                return Result.Failure(NotFound);
            }

            var reason = userId != actor.UserId ? "AdminRevoked" : sessionId == actor.SessionId ? "Logout" : "UserRevoked";
            if (await Sessions.RevokeAsync(s, sessionId, reason, now))
            {
                await s.AuditAsync(actor, "IDENTITY.SESSION_REVOKED", "Session", sessionId, after: new { userId, reason });
            }

            return Result.Success();
        }, cancellationToken);

    /// <summary>Ends every session of a user the actor manages.</summary>
    public Task<Result> RevokeAllAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var user = await UserAccess.LockManagedAsync(s, actor, userId, now, allowSelf: true);
            if (!user.IsSuccess)
            {
                return user;
            }

            var count = await Sessions.RevokeAllAsync(s, userId, "AdminRevoked", now);
            if (count > 0)
            {
                await s.AuditAsync(actor, "IDENTITY.SESSION_REVOKED", "User", userId, after: new { reason = "AdminRevoked", count });
            }

            return Result.Success();
        }, cancellationToken);
}
