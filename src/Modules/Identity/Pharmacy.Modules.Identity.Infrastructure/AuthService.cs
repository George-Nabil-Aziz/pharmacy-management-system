using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record LoginResult(string AccessToken, int ExpiresInSeconds, Guid SessionId, Guid UserId, Guid OrganizationId, string RefreshToken, bool MustChangePassword);

public sealed record RefreshResult(string AccessToken, int ExpiresInSeconds, Guid SessionId, string RefreshToken);

/// <summary>
/// Login, logout, sessions and refresh-token rotation (US-01-02, US-01-03, US-01-04, US-01-05).
/// <list type="bullet">
/// <item>Failures are indistinguishable: wrong password, unknown e-mail and deactivated user all return
/// <c>IDENTITY.INVALID_CREDENTIALS</c> (see <see cref="Credentials"/>, which also holds the lockout).</item>
/// <item>At most 10 active sessions per user; the least recently active one is revoked.</item>
/// <item>Refresh tokens rotate on every use. Presenting a rotated token revokes the whole session (CS-12).
/// Sliding expiry 14 days, absolute expiry 30 days from login.</item>
/// </list>
/// </summary>
public sealed class AuthService(string connectionString, TokenService tokens, TimeProvider clock)
{
    public const int MaxActiveSessions = 10;
    public static readonly TimeSpan RefreshSlidingLifetime = TimeSpan.FromDays(14);
    public static readonly TimeSpan RefreshAbsoluteLifetime = TimeSpan.FromDays(30);

    private static readonly Error RefreshInvalid = new("IDENTITY.REFRESH_TOKEN_INVALID", "The session has ended. Please sign in again.", ErrorKind.Unauthenticated);
    private static readonly Error RefreshReused = new("IDENTITY.REFRESH_TOKEN_REUSED", "The session has ended. Please sign in again.", ErrorKind.Unauthenticated);
    private static readonly Error CurrentPasswordInvalid = new("IDENTITY.CURRENT_PASSWORD_INVALID", "The current password is incorrect.", ErrorKind.Validation);

    private readonly Db _db = new(connectionString);

    private sealed record FamilyToken(Guid Id, Guid SessionId, DateTime IssuedAt, DateTime? RotatedAt, DateTime SessionCreatedAt, DateTime? SessionRevokedAt, Guid UserId, Guid OrganizationId, string UserStatus);

    public Task<Result<LoginResult>> LoginAsync(string email, string password, string? ipAddress, string? userAgent, string? correlationId = null, CancellationToken cancellationToken = default)
        => _db.CommitAlwaysAsync(async s =>
        {
            var normalized = EmailAddress.Normalize(email);
            var now = clock.GetUtcNow().UtcDateTime;
            var source = new AttemptSource(ipAddress, userAgent, correlationId);
            var verified = await Credentials.VerifyAsync(s, normalized, password ?? string.Empty, source, now);
            if (!verified.IsSuccess)
            {
                return Result<LoginResult>.Failure(verified.Error!);
            }

            var user = verified.Value!;
            var sessionId = Guid.CreateVersion7();
            await s.ExecuteAsync("""
                INSERT INTO identity.sessions (id, organization_id, user_id, created_at, last_activity_at, ip_address, user_agent)
                VALUES (@id, @org, @user, @now, @now, @ip, @ua)
                """, ("id", sessionId), ("org", user.OrganizationId), ("user", user.Id), ("now", now), ("ip", ipAddress), ("ua", Credentials.Truncate(userAgent, 300)));
            await s.ExecuteAsync("""
                UPDATE identity.sessions SET revoked_at = @now, revoke_reason = 'SessionLimit'
                WHERE id IN (SELECT id FROM identity.sessions WHERE user_id = @user AND revoked_at IS NULL
                             ORDER BY last_activity_at DESC, created_at DESC OFFSET @max)
                """, ("now", now), ("user", user.Id), ("max", MaxActiveSessions));

            var refreshToken = await IssueRefreshTokenAsync(s, sessionId, now);
            await Credentials.RecordAsync(s, user.Id, TokenService.Hash(normalized), source, "Succeeded", null, now);
            await s.ExecuteAsync("UPDATE identity.users SET last_login_at = @now WHERE id = @id", ("now", now), ("id", user.Id));
            return Result<LoginResult>.Success(new LoginResult(tokens.CreateAccessToken(user.Id, user.OrganizationId, sessionId),
                (int)TokenService.AccessTokenLifetime.TotalSeconds, sessionId, user.Id, user.OrganizationId, refreshToken, user.MustChangePassword));
        }, cancellationToken);

    public Task<Result<RefreshResult>> RefreshAsync(string refreshToken, string? correlationId = null, CancellationToken cancellationToken = default)
        => _db.CommitAlwaysAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var token = await s.FirstAsync("""
                SELECT rt.id, rt.session_id, rt.issued_at, rt.rotated_at, s.created_at, s.revoked_at, s.user_id, s.organization_id, u.status
                FROM identity.refresh_tokens rt
                JOIN identity.sessions s ON s.id = rt.session_id
                JOIN identity.users u ON u.id = s.user_id
                WHERE rt.token_hash = @hash
                FOR UPDATE OF rt, s
                """, r => new FamilyToken(r.GetGuid(0), r.GetGuid(1), r.GetDateTime(2), r.IsDBNull(3) ? null : r.GetDateTime(3), r.GetDateTime(4),
                    r.IsDBNull(5) ? null : r.GetDateTime(5), r.GetGuid(6), r.GetGuid(7), r.GetString(8)),
                ("hash", TokenService.Hash(refreshToken ?? string.Empty)));
            if (token is null || token.SessionRevokedAt is not null)
            {
                return Result<RefreshResult>.Failure(RefreshInvalid);
            }

            if (token.RotatedAt is not null)
            {
                // A rotated token was presented again: someone holds a stolen copy. End the whole family (CS-12).
                await Sessions.RevokeAsync(s, token.SessionId, "TokenReuse", now);
                await s.AuditOwnAsync(token.OrganizationId, token.UserId, "IDENTITY.REFRESH_TOKEN_REUSE_DETECTED", correlationId, new { token.SessionId });
                await IdentityEmails.QueueTokenReusedAsync(s, (await Credentials.FindAsync(s, token.UserId))!, now);
                return Result<RefreshResult>.Failure(RefreshReused);
            }

            var expired = now - token.SessionCreatedAt > RefreshAbsoluteLifetime || now - token.IssuedAt > RefreshSlidingLifetime;
            if (expired || token.UserStatus is not ("Active" or "Locked"))
            {
                await Sessions.RevokeAsync(s, token.SessionId, expired ? "Expired" : "UserInactive", now);
                return Result<RefreshResult>.Failure(RefreshInvalid);
            }

            await s.ExecuteAsync("UPDATE identity.refresh_tokens SET rotated_at = @now WHERE id = @id", ("now", now), ("id", token.Id));
            await s.ExecuteAsync("UPDATE identity.sessions SET last_activity_at = @now WHERE id = @id", ("now", now), ("id", token.SessionId));
            var next = await IssueRefreshTokenAsync(s, token.SessionId, now);
            return Result<RefreshResult>.Success(new RefreshResult(tokens.CreateAccessToken(token.UserId, token.OrganizationId, token.SessionId),
                (int)TokenService.AccessTokenLifetime.TotalSeconds, token.SessionId, next));
        }, cancellationToken);

    /// <summary>
    /// Changes the signed-in user's password (US-01-05): policy check, no reuse of the last 5 passwords, the other
    /// sessions are revoked and the current one stays. A wrong current password counts toward the lockout.
    /// </summary>
    public async Task<Result> ChangePasswordAsync(Guid userId, Guid currentSessionId, string currentPassword, string newPassword, string? correlationId = null, CancellationToken cancellationToken = default)
        => await _db.CommitAlwaysAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var email = await s.ScalarAsync<string>("SELECT email FROM identity.users WHERE id = @id", ("id", userId));
            var verified = await Credentials.VerifyAsync(s, email!, currentPassword ?? string.Empty, new AttemptSource(null, null, correlationId), now);
            if (!verified.IsSuccess)
            {
                return Result<bool>.Failure(verified.Error == Credentials.Invalid ? CurrentPasswordInvalid : verified.Error!);
            }

            var user = verified.Value!;
            var refused = await UserPasswords.ChangeAsync(s, userId, user.Email, user.PasswordHash, newPassword ?? string.Empty, "newPassword", now);
            if (refused is not null)
            {
                return Result<bool>.Failure(refused);
            }

            await Sessions.RevokeAllAsync(s, userId, "PasswordChanged", now, except: currentSessionId);
            await UserTokens.InvalidateAsync(s, userId, UserTokens.PasswordReset, now); // a link that was asked for before
            await s.AuditOwnAsync(user.OrganizationId, userId, "IDENTITY.PASSWORD_CHANGED", correlationId);
            await IdentityEmails.QueuePasswordChangedAsync(s, user, now);
            return Result<bool>.Success(true);
        }, cancellationToken);

    /// <summary>Records a login refused by the rate limiter (US-01-07-AC8).</summary>
    public async Task RecordRateLimitedAsync(string email, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        await using var s = await _db.OpenAsync(cancellationToken);
        await Credentials.RecordAsync(s, null, TokenService.Hash(EmailAddress.Normalize(email)), new AttemptSource(ipAddress, userAgent, null), "RateLimited", "COMMON.RATE_LIMITED", clock.GetUtcNow().UtcDateTime);
    }

    /// <summary>Ends one session. Repeating it, or an unknown session, has no effect (US-01-04-AC2).</summary>
    public async Task LogoutAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        await using var s = await _db.OpenAsync(cancellationToken);
        await Sessions.RevokeAsync(s, sessionId, "Logout", clock.GetUtcNow().UtcDateTime);
    }

    /// <summary>Ends the session a refresh cookie belongs to, also when the access token has already expired.</summary>
    public async Task LogoutAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        Guid sessionId;
        await using (var s = await _db.OpenAsync(cancellationToken))
        {
            sessionId = await s.ScalarAsync<Guid>("SELECT session_id FROM identity.refresh_tokens WHERE token_hash = @h", ("h", TokenService.Hash(refreshToken)));
        }

        await LogoutAsync(sessionId, cancellationToken);
    }

    /// <summary>Ends every session of the user, the current one included (US-01-04-AC3).</summary>
    public Task<Result> LogoutAllAsync(Guid organizationId, Guid userId, string? correlationId = null, CancellationToken cancellationToken = default)
        => _db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            await s.ExecuteAsync("UPDATE identity.users SET security_stamp = @stamp, updated_at = @now WHERE id = @u", ("stamp", Guid.NewGuid()), ("now", now), ("u", userId));
            var count = await Sessions.RevokeAllAsync(s, userId, "LogoutAll", now);
            await s.AuditOwnAsync(organizationId, userId, "IDENTITY.SESSION_REVOKED", correlationId, new { reason = "LogoutAll", count });
            return Result.Success();
        }, cancellationToken);

    private static async Task<string> IssueRefreshTokenAsync(DbSession s, Guid sessionId, DateTime now)
    {
        var token = TokenService.CreateToken();
        await s.ExecuteAsync("INSERT INTO identity.refresh_tokens (id, session_id, token_hash, issued_at) VALUES (@id, @s, @h, @now)",
            ("id", Guid.CreateVersion7()), ("s", sessionId), ("h", TokenService.Hash(token)), ("now", now));
        return token;
    }
}
