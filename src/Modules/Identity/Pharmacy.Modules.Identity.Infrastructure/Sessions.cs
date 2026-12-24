using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Revoking sessions. A session and its refresh tokens are one family, and every request checks the session, so a
/// revocation takes effect with the next request.
/// </summary>
internal static class Sessions
{
    /// <summary>False when the session was already revoked.</summary>
    public static async Task<bool> RevokeAsync(DbSession s, Guid sessionId, string reason, DateTime now)
        => await s.ExecuteAsync("UPDATE identity.sessions SET revoked_at = @now, revoke_reason = @r WHERE id = @id AND revoked_at IS NULL",
            ("now", now), ("r", reason), ("id", sessionId)) > 0;

    /// <summary>Revokes the user's sessions, optionally keeping one, and returns how many were active.</summary>
    public static Task<int> RevokeAllAsync(DbSession s, Guid userId, string reason, DateTime now, Guid? except = null)
        => s.ExecuteAsync("""
            UPDATE identity.sessions SET revoked_at = @now, revoke_reason = @r
            WHERE user_id = @u AND revoked_at IS NULL AND id IS DISTINCT FROM @except::uuid
            """, ("now", now), ("r", reason), ("u", userId), ("except", except));
}
