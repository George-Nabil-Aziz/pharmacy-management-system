using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Status changes by an administrator (US-01-07).</summary>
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
}
