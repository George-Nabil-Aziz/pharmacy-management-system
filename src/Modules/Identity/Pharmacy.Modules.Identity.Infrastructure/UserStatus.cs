using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Status changes by an administrator: unlock (US-01-07), deactivate and reactivate (US-01-15).</summary>
public sealed class UserStatus(Db db, TimeProvider clock)
{
    /// <summary>Ends a lockout early.</summary>
    public Task<Result> UnlockAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var user = await UserAccess.LockManagedAsync(s, actor, userId, now, clearLoginLock: true);
            if (!user.IsSuccess || user.Value!.Status != "Locked")
            {
                return Result.Failure(user.Error ?? UserAccess.InvalidTransition);
            }

            await Credentials.SetLockedUntilAsync(s, userId, null, now);
            await s.AuditAsync(actor, "IDENTITY.ACCOUNT_UNLOCKED", "User", userId, before: new { user.Value.LockedUntil });
            return Result.Success();
        }, cancellationToken);

    /// <summary>Ends the user's access at once; the user stays in the database for history.</summary>
    public Task<Result> DeactivateAsync(Actor actor, Guid userId, string? reason, CancellationToken cancellationToken)
    {
        var text = reason?.Trim() ?? "";
        if (text.Length is < 3 or > 500)
        {
            return Task.FromResult(Result.Failure(Errors.Validation(("reason", "IDENTITY.REASON_REQUIRED"))));
        }

        return db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            await Owners.LockAsync(s, actor.OrganizationId);
            var user = await UserAccess.LockManagedAsync(s, actor, userId, now);
            if (!user.IsSuccess || user.Value!.Status is not ("Active" or "Locked"))
            {
                return Result.Failure(user.Error ?? UserAccess.InvalidTransition);
            }

            if (user.Value.IsOwner && !await Owners.AnotherIsActiveAsync(s, actor.OrganizationId, userId, now))
            {
                return Result.Failure(Owners.LastOwner);
            }

            await DeactivateAsync(s, actor, userId, text, now);
            return Result.Success();
        }, cancellationToken);
    }

    /// <summary>Allows the user to sign in again. Old sessions stay ended.</summary>
    public Task<Result> ReactivateAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var user = await UserAccess.LockManagedAsync(s, actor, userId, now, clearLoginLock: true);
            if (!user.IsSuccess || user.Value!.Status != "Deactivated")
            {
                return Result.Failure(user.Error ?? UserAccess.InvalidTransition);
            }

            await s.ExecuteAsync("""
                UPDATE identity.users SET status = 'Active', locked_until = NULL, deactivated_at = NULL, deactivated_by = NULL, deactivation_reason = NULL, updated_at = @now
                WHERE id = @u
                """, ("now", now), ("u", userId));
            await s.AuditAsync(actor, "IDENTITY.USER_REACTIVATED", "User", userId);
            return Result.Success();
        }, cancellationToken);

    /// <summary>The change itself, after every check, on the caller's transaction.</summary>
    internal static async Task DeactivateAsync(DbSession s, Actor actor, Guid userId, string reason, DateTime now)
    {
        await s.ExecuteAsync("""
            UPDATE identity.users SET status = 'Deactivated', locked_until = NULL, deactivated_at = @now, deactivated_by = @by, deactivation_reason = @reason,
                   security_stamp = @stamp, updated_at = @now
            WHERE id = @u
            """, ("now", now), ("by", actor.UserId), ("reason", reason), ("stamp", Guid.NewGuid()), ("u", userId));
        var revokedSessions = await Sessions.RevokeAllAsync(s, userId, "Deactivated", now);
        await UserTokens.InvalidateAsync(s, userId, UserTokens.PasswordReset, now);
        await UserTokens.InvalidateAsync(s, userId, UserTokens.Invitation, now);
        await s.AuditAsync(actor, "IDENTITY.USER_DEACTIVATED", "User", userId, after: new { reason, revokedSessions });
    }
}
