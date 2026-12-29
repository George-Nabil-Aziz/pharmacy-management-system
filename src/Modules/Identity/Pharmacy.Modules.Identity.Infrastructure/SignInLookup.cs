using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Sign-ins for other modules (suspicious activity).</summary>
public sealed class SignInLookup(Db db) : ISignInHistory
{
    public async Task<IReadOnlyList<SignInAttempt>> ListAsync(Guid organizationId, DateTimeOffset from, DateTimeOffset until, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("""
            SELECT a.id, a.user_id, a.occurred_at, a.outcome = 'Succeeded' FROM identity.login_attempts a JOIN identity.users u ON u.id = a.user_id
            WHERE u.organization_id = @o AND a.occurred_at >= @from AND a.occurred_at < @until AND a.outcome IN ('Succeeded', 'Failed', 'Locked', 'MfaFailed') ORDER BY a.occurred_at, a.id
            """, r => new SignInAttempt(r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateTimeOffset>(2), r.GetBoolean(3)), ("o", organizationId), ("from", from), ("until", until));
    }
}
