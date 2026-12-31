using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Single-use tokens sent by e-mail. Only the hash is stored (BR-01-021), and a user has at most one usable token of a
/// kind. Issue and consume while holding the lock on the user row.
/// </summary>
internal static class UserTokens
{
    public const string PasswordReset = "PasswordReset";
    public const string Invitation = "Invitation";
    public const string EmailConfirmation = "EmailConfirmation";

    public static readonly Error Invalid = new("IDENTITY.TOKEN_INVALID_OR_EXPIRED", "The link is not valid any more. Ask for a new one.", ErrorKind.Validation);

    /// <summary>Invalidates the previous token and returns the new one.</summary>
    public static async Task<string> IssueAsync(DbSession s, Guid organizationId, Guid userId, string kind, TimeSpan lifetime, DateTime now, Guid? issuedBy = null, string? ip = null)
    {
        await InvalidateAsync(s, userId, kind, now);
        var token = TokenService.CreateToken();
        await s.ExecuteAsync("""
            INSERT INTO identity.user_tokens (id, organization_id, user_id, kind, token_hash, issued_at, expires_at, issued_by_user_id, requested_from_ip)
            VALUES (@id, @o, @u, @kind, @h, @now, @expires, @by, @ip)
            """, ("id", Guid.CreateVersion7()), ("o", organizationId), ("u", userId), ("kind", kind), ("h", TokenService.Hash(token)),
            ("now", now), ("expires", now + lifetime), ("by", issuedBy), ("ip", ip));
        return token;
    }

    public static Task InvalidateAsync(DbSession s, Guid userId, string kind, DateTime now)
        => s.ExecuteAsync("UPDATE identity.user_tokens SET invalidated_at = @now WHERE user_id = @u AND kind = @kind AND consumed_at IS NULL AND invalidated_at IS NULL",
            ("now", now), ("u", userId), ("kind", kind));

    /// <summary>The e-mail address of the user a usable token belongs to, or null.</summary>
    public static Task<string?> FindEmailAsync(DbSession s, string kind, string token, DateTime now)
        => s.ScalarAsync<string>("""
            SELECT u.email FROM identity.user_tokens t JOIN identity.users u ON u.id = t.user_id
            WHERE t.token_hash = @h AND t.kind = @kind AND t.consumed_at IS NULL AND t.invalidated_at IS NULL AND t.expires_at > @now
            """, ("h", TokenService.Hash(token)), ("kind", kind), ("now", now));

    /// <summary>
    /// Uses the token up; false when it was used, replaced or expired in the meantime. Whoever has it can read the e-mails of the user, so the
    /// address is confirmed too.
    /// </summary>
    public static async Task<bool> ConsumeAsync(DbSession s, string kind, string token, DateTime now)
        => await s.ExecuteAsync("""
            WITH used AS (UPDATE identity.user_tokens SET consumed_at = @now
                WHERE token_hash = @h AND kind = @kind AND consumed_at IS NULL AND invalidated_at IS NULL AND expires_at > @now RETURNING user_id)
            UPDATE identity.users u SET email_confirmed_at = COALESCE(u.email_confirmed_at, @now) FROM used WHERE u.id = used.user_id
            """, ("now", now), ("h", TokenService.Hash(token)), ("kind", kind)) == 1;
}
