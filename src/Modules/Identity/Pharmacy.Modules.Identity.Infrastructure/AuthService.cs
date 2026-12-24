using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record LoginResult(string AccessToken, int ExpiresInSeconds, Guid SessionId, Guid UserId, Guid OrganizationId, string RefreshToken, bool MustChangePassword);

public sealed record RefreshResult(string AccessToken, int ExpiresInSeconds, Guid SessionId, string RefreshToken);

/// <summary>
/// Login, lockout, sessions and refresh-token rotation (US-01-02, US-01-03, US-01-07).
/// <list type="bullet">
/// <item>Failures are indistinguishable: wrong password, unknown e-mail and deactivated user all return
/// <c>IDENTITY.INVALID_CREDENTIALS</c>, and a password hash is always verified so response times match.</item>
/// <item>5 consecutive failures lock the e-mail for 15 minutes, keyed by the e-mail hash so unknown e-mails lock too.</item>
/// <item>At most 10 active sessions per user; the least recently active one is revoked.</item>
/// <item>Refresh tokens rotate on every use. Presenting a rotated token revokes the whole session (CS-12).
/// Sliding expiry 14 days, absolute expiry 30 days from login.</item>
/// </list>
/// </summary>
public sealed class AuthService(string connectionString, TokenService tokens, TimeProvider clock)
{
    public const int MaxFailedAttempts = 5;
    public const int MaxActiveSessions = 10;
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan RefreshSlidingLifetime = TimeSpan.FromDays(14);
    public static readonly TimeSpan RefreshAbsoluteLifetime = TimeSpan.FromDays(30);

    private static readonly string DummyHash = UserStore.Hasher.HashPassword(new object(), "dummy-password-for-timing-1");

    private static readonly Error InvalidCredentials = new("IDENTITY.INVALID_CREDENTIALS", "The e-mail or password is incorrect.", ErrorKind.Unauthenticated);
    private static readonly Error RefreshInvalid = new("IDENTITY.REFRESH_TOKEN_INVALID", "The session has ended. Please sign in again.", ErrorKind.Unauthenticated);
    private static readonly Error RefreshReused = new("IDENTITY.REFRESH_TOKEN_REUSED", "The session has ended. Please sign in again.", ErrorKind.Unauthenticated);

    public async Task<Result<LoginResult>> LoginAsync(string email, string password, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        var normalized = EmailAddress.Normalize(email);
        var emailHash = TokenService.Hash(normalized);
        var now = clock.GetUtcNow().UtcDateTime;

        await using var connection = await OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);

        // Serialize attempts for the same e-mail on its lock row.
        var (failedCount, lockedUntil) = await LockRowForUpdateAsync(connection, tx, emailHash, cancellationToken);
        var user = await FindUserAsync(connection, tx, normalized, cancellationToken);

        if (lockedUntil is not null && lockedUntil > now)
        {
            await RecordAttemptAsync(connection, tx, user?.Id, emailHash, ipAddress, userAgent, "Locked", "IDENTITY.ACCOUNT_LOCKED", now, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return Result<LoginResult>.Failure(Locked(lockedUntil.Value - now));
        }

        var passwordOk = UserStore.Hasher.VerifyHashedPassword(new object(), user?.PasswordHash ?? DummyHash, password ?? string.Empty)
                         != PasswordVerificationResult.Failed;
        var canSignIn = user is not null && passwordOk && user.Status is "Active" or "Locked";

        if (!canSignIn)
        {
            failedCount++;
            var lockNow = failedCount >= MaxFailedAttempts;
            DateTime? newLockedUntil = lockNow ? now.Add(LockoutDuration) : null;
            await UpdateLockAsync(connection, tx, emailHash, lockNow ? 0 : failedCount, newLockedUntil, cancellationToken);
            if (lockNow && user is not null && user.Status is "Active" or "Locked")
            {
                await SetUserLockedAsync(connection, tx, user.Id, newLockedUntil, now, cancellationToken);
            }

            await RecordAttemptAsync(connection, tx, user?.Id, emailHash, ipAddress, userAgent, lockNow ? "Locked" : "Failed",
                lockNow ? "IDENTITY.ACCOUNT_LOCKED" : "IDENTITY.INVALID_CREDENTIALS", now, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return Result<LoginResult>.Failure(lockNow ? Locked(LockoutDuration) : InvalidCredentials);
        }

        // Success: clear the lockout, re-activate an expired lock, open a session.
        await UpdateLockAsync(connection, tx, emailHash, 0, null, cancellationToken);
        if (user!.Status == "Locked")
        {
            await SetUserLockedAsync(connection, tx, user.Id, null, now, cancellationToken);
        }

        var sessionId = Guid.CreateVersion7();
        await ExecuteAsync(connection, tx, """
            INSERT INTO identity.sessions (id, organization_id, user_id, created_at, last_activity_at, ip_address, user_agent)
            VALUES (@id, @org, @user, @now, @now, @ip, @ua)
            """, cancellationToken, ("id", sessionId), ("org", user.OrganizationId), ("user", user.Id), ("now", now),
            ("ip", (object?)ipAddress ?? DBNull.Value), ("ua", (object?)Truncate(userAgent, 300) ?? DBNull.Value));

        await ExecuteAsync(connection, tx, """
            UPDATE identity.sessions SET revoked_at = @now, revoke_reason = 'SessionLimit'
            WHERE id IN (SELECT id FROM identity.sessions WHERE user_id = @user AND revoked_at IS NULL
                         ORDER BY last_activity_at DESC, created_at DESC OFFSET @max)
            """, cancellationToken, ("now", now), ("user", user.Id), ("max", MaxActiveSessions));

        var refreshToken = await IssueRefreshTokenAsync(connection, tx, sessionId, now, cancellationToken);
        await RecordAttemptAsync(connection, tx, user.Id, emailHash, ipAddress, userAgent, "Succeeded", null, now, cancellationToken);
        await tx.CommitAsync(cancellationToken);

        var accessToken = tokens.CreateAccessToken(user.Id, user.OrganizationId, sessionId);
        return Result<LoginResult>.Success(new LoginResult(accessToken, (int)TokenService.AccessTokenLifetime.TotalSeconds, sessionId, user.Id, user.OrganizationId, refreshToken, user.MustChangePassword));
    }

    public async Task<Result<RefreshResult>> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return Result<RefreshResult>.Failure(RefreshInvalid);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        await using var connection = await OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);

        Guid tokenId, sessionId, userId, organizationId;
        DateTime issuedAt, sessionCreatedAt;
        DateTime? rotatedAt, sessionRevokedAt;
        string userStatus;
        await using (var find = new NpgsqlCommand("""
            SELECT rt.id, rt.session_id, rt.issued_at, rt.rotated_at, s.created_at, s.revoked_at, s.user_id, s.organization_id, u.status
            FROM identity.refresh_tokens rt
            JOIN identity.sessions s ON s.id = rt.session_id
            JOIN identity.users u ON u.id = s.user_id
            WHERE rt.token_hash = @hash
            FOR UPDATE OF rt, s
            """, connection, tx))
        {
            find.Parameters.AddWithValue("hash", TokenService.Hash(refreshToken));
            await using var reader = await find.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return Result<RefreshResult>.Failure(RefreshInvalid);
            }

            tokenId = reader.GetGuid(0);
            sessionId = reader.GetGuid(1);
            issuedAt = reader.GetDateTime(2);
            rotatedAt = reader.IsDBNull(3) ? null : reader.GetDateTime(3);
            sessionCreatedAt = reader.GetDateTime(4);
            sessionRevokedAt = reader.IsDBNull(5) ? null : reader.GetDateTime(5);
            userId = reader.GetGuid(6);
            organizationId = reader.GetGuid(7);
            userStatus = reader.GetString(8);
        }

        if (sessionRevokedAt is not null)
        {
            return Result<RefreshResult>.Failure(RefreshInvalid);
        }

        if (rotatedAt is not null)
        {
            // A rotated token was presented again: someone holds a stolen copy. End the whole family (CS-12).
            await RevokeSessionAsync(connection, tx, sessionId, "TokenReuse", now, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return Result<RefreshResult>.Failure(RefreshReused);
        }

        var expired = now - sessionCreatedAt > RefreshAbsoluteLifetime || now - issuedAt > RefreshSlidingLifetime;
        if (expired || userStatus is not ("Active" or "Locked"))
        {
            await RevokeSessionAsync(connection, tx, sessionId, expired ? "Expired" : "UserInactive", now, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return Result<RefreshResult>.Failure(RefreshInvalid);
        }

        await ExecuteAsync(connection, tx, "UPDATE identity.refresh_tokens SET rotated_at = @now WHERE id = @id", cancellationToken, ("now", now), ("id", tokenId));
        await ExecuteAsync(connection, tx, "UPDATE identity.sessions SET last_activity_at = @now WHERE id = @id", cancellationToken, ("now", now), ("id", sessionId));
        var newRefreshToken = await IssueRefreshTokenAsync(connection, tx, sessionId, now, cancellationToken);
        await tx.CommitAsync(cancellationToken);

        var accessToken = tokens.CreateAccessToken(userId, organizationId, sessionId);
        return Result<RefreshResult>.Success(new RefreshResult(accessToken, (int)TokenService.AccessTokenLifetime.TotalSeconds, sessionId, newRefreshToken));
    }

    /// <summary>
    /// Changes the signed-in user's password (US-01-05): policy check, no reuse of the last 5 passwords, the other
    /// sessions are revoked and the current one stays. A wrong current password counts toward the lockout.
    /// </summary>
    public async Task<Result> ChangePasswordAsync(Guid userId, Guid currentSessionId, string currentPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var connection = await OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);

        string email, currentHash;
        await using (var find = new NpgsqlCommand("SELECT email, password_hash FROM identity.users WHERE id = @id AND status = 'Active' FOR UPDATE", connection, tx))
        {
            find.Parameters.AddWithValue("id", userId);
            await using var reader = await find.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken) || reader.IsDBNull(1))
            {
                return Result.Failure(new Error("IDENTITY.UNAUTHENTICATED", "Authentication is required.", ErrorKind.Unauthenticated));
            }

            email = reader.GetString(0);
            currentHash = reader.GetString(1);
        }

        var emailHash = TokenService.Hash(email);
        var (failedCount, lockedUntil) = await LockRowForUpdateAsync(connection, tx, emailHash, cancellationToken);
        if (lockedUntil is not null && lockedUntil > now)
        {
            return Result.Failure(Locked(lockedUntil.Value - now));
        }

        if (UserStore.Hasher.VerifyHashedPassword(new object(), currentHash, currentPassword ?? string.Empty) == PasswordVerificationResult.Failed)
        {
            failedCount++;
            var lockNow = failedCount >= MaxFailedAttempts;
            DateTime? until = lockNow ? now.Add(LockoutDuration) : null;
            await UpdateLockAsync(connection, tx, emailHash, lockNow ? 0 : failedCount, until, cancellationToken);
            if (lockNow)
            {
                await SetUserLockedAsync(connection, tx, userId, until, now, cancellationToken);
            }

            await RecordAttemptAsync(connection, tx, userId, emailHash, null, null, lockNow ? "Locked" : "Failed", "IDENTITY.CURRENT_PASSWORD_INVALID", now, cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return Result.Failure(lockNow
                ? Locked(LockoutDuration)
                : new Error("IDENTITY.CURRENT_PASSWORD_INVALID", "The current password is incorrect.", ErrorKind.Validation));
        }

        var violations = PasswordPolicy.Check(newPassword ?? string.Empty, email).ToList();
        if (violations.Count == 0 && await IsRecentPasswordAsync(connection, tx, userId, currentHash, newPassword!, cancellationToken))
        {
            violations.Add("IDENTITY.PASSWORD_REUSED");
        }

        if (violations.Count > 0)
        {
            return Result.Failure(new Error("COMMON.VALIDATION_FAILED", "The new password does not meet the password rules.", ErrorKind.Validation,
                new Dictionary<string, string[]> { ["newPassword"] = [.. violations] }));
        }

        await ExecuteAsync(connection, tx, "INSERT INTO identity.password_history (user_id, password_hash, created_at) VALUES (@u, @h, @now)", cancellationToken,
            ("u", userId), ("h", currentHash), ("now", now));
        await ExecuteAsync(connection, tx, """
            UPDATE identity.users SET password_hash = @h, must_change_password = false, security_stamp = @stamp, updated_at = @now WHERE id = @u
            """, cancellationToken, ("h", UserStore.Hasher.HashPassword(new object(), newPassword!)), ("stamp", Guid.NewGuid()), ("now", now), ("u", userId));
        await ExecuteAsync(connection, tx, """
            UPDATE identity.sessions SET revoked_at = @now, revoke_reason = 'PasswordChanged'
            WHERE user_id = @u AND id <> @current AND revoked_at IS NULL
            """, cancellationToken, ("now", now), ("u", userId), ("current", currentSessionId));
        await UpdateLockAsync(connection, tx, emailHash, 0, null, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return Result.Success();
    }

    private static async Task<bool> IsRecentPasswordAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid userId, string currentHash, string candidate, CancellationToken cancellationToken)
    {
        var hashes = new List<string> { currentHash };
        await using (var history = new NpgsqlCommand(
            "SELECT password_hash FROM identity.password_history WHERE user_id = @u ORDER BY created_at DESC LIMIT @n", connection, tx))
        {
            history.Parameters.AddWithValue("u", userId);
            history.Parameters.AddWithValue("n", PasswordPolicy.HistoryDepth - 1);
            await using var reader = await history.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                hashes.Add(reader.GetString(0));
            }
        }

        return hashes.Any(h => UserStore.Hasher.VerifyHashedPassword(new object(), h, candidate) != PasswordVerificationResult.Failed);
    }

    /// <summary>Records a login refused by the rate limiter (US-01-07-AC8).</summary>
    public async Task RecordRateLimitedAsync(string email, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        await RecordAttemptAsync(connection, tx, null, TokenService.Hash(EmailAddress.Normalize(email)), ipAddress, userAgent, "RateLimited", "COMMON.RATE_LIMITED", clock.GetUtcNow().UtcDateTime, cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    public async Task LogoutAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        await RevokeSessionAsync(connection, tx, sessionId, "Logout", clock.GetUtcNow().UtcDateTime, cancellationToken);
        await tx.CommitAsync(cancellationToken);
    }

    private static Error Locked(TimeSpan remaining)
    {
        var seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        return new Error("IDENTITY.ACCOUNT_LOCKED",
            string.Create(CultureInfo.InvariantCulture, $"Too many failed attempts. Try again later (retryAfterSeconds={seconds})."),
            ErrorKind.Locked,
            Extensions: new Dictionary<string, object?> { ["retryAfterSeconds"] = seconds });
    }

    private sealed record UserRow(Guid Id, Guid OrganizationId, string? PasswordHash, string Status, bool MustChangePassword);

    private static async Task<UserRow?> FindUserAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string email, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "SELECT id, organization_id, password_hash, status, must_change_password FROM identity.users WHERE email = @email FOR UPDATE", connection, tx);
        command.Parameters.AddWithValue("email", email);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new UserRow(reader.GetGuid(0), reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3), reader.GetBoolean(4))
            : null;
    }

    private static async Task<(int FailedCount, DateTime? LockedUntil)> LockRowForUpdateAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string emailHash, CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, tx, "INSERT INTO identity.login_locks (email_hash) VALUES (@h) ON CONFLICT DO NOTHING", cancellationToken, ("h", emailHash));
        await using var command = new NpgsqlCommand("SELECT failed_count, locked_until FROM identity.login_locks WHERE email_hash = @h FOR UPDATE", connection, tx);
        command.Parameters.AddWithValue("h", emailHash);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return (reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1));
    }

    private static Task UpdateLockAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string emailHash, int failedCount, DateTime? lockedUntil, CancellationToken cancellationToken)
        => ExecuteAsync(connection, tx, "UPDATE identity.login_locks SET failed_count = @c, locked_until = @u WHERE email_hash = @h", cancellationToken,
            ("c", failedCount), ("u", (object?)lockedUntil ?? DBNull.Value), ("h", emailHash));

    private static Task SetUserLockedAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid userId, DateTime? lockedUntil, DateTime now, CancellationToken cancellationToken)
        => ExecuteAsync(connection, tx, "UPDATE identity.users SET status = @s, locked_until = @u, updated_at = @now WHERE id = @id", cancellationToken,
            ("s", lockedUntil is null ? "Active" : "Locked"), ("u", (object?)lockedUntil ?? DBNull.Value), ("now", now), ("id", userId));

    private static Task RevokeSessionAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid sessionId, string reason, DateTime now, CancellationToken cancellationToken)
        => ExecuteAsync(connection, tx, "UPDATE identity.sessions SET revoked_at = @now, revoke_reason = @r WHERE id = @id AND revoked_at IS NULL", cancellationToken,
            ("now", now), ("r", reason), ("id", sessionId));

    private static async Task<string> IssueRefreshTokenAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid sessionId, DateTime now, CancellationToken cancellationToken)
    {
        var token = TokenService.CreateRefreshToken();
        await ExecuteAsync(connection, tx, "INSERT INTO identity.refresh_tokens (id, session_id, token_hash, issued_at) VALUES (@id, @s, @h, @now)", cancellationToken,
            ("id", Guid.CreateVersion7()), ("s", sessionId), ("h", TokenService.Hash(token)), ("now", now));
        return token;
    }

    private static Task RecordAttemptAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid? userId, string emailHash, string? ip, string? userAgent, string outcome, string? failureCode, DateTime now, CancellationToken cancellationToken)
        => ExecuteAsync(connection, tx, """
            INSERT INTO identity.login_attempts (id, user_id, email_hash, ip_address, user_agent, outcome, failure_code, occurred_at)
            VALUES (@id, @user, @h, @ip, @ua, @outcome, @code, @now)
            """, cancellationToken,
            ("id", Guid.CreateVersion7()), ("user", (object?)userId ?? DBNull.Value), ("h", emailHash), ("ip", (object?)ip ?? DBNull.Value),
            ("ua", (object?)Truncate(userAgent, 300) ?? DBNull.Value), ("outcome", outcome), ("code", (object?)failureCode ?? DBNull.Value), ("now", now));

    private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction tx, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
#pragma warning disable CA2100 // SQL text is a constant of this class; values are parameters.
        await using var command = new NpgsqlCommand(sql, connection, tx);
#pragma warning restore CA2100
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
