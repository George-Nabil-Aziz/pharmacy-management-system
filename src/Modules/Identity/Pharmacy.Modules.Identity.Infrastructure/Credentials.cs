using System.Globalization;
using Microsoft.AspNetCore.Identity;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>The account columns needed to authenticate someone and to write to them.</summary>
internal sealed record Account(Guid Id, Guid OrganizationId, string Email, string FullName, string Language, string? PasswordHash, string Status, bool MustChangePassword);

/// <summary>Where a password was typed, for the login history and the audit log.</summary>
internal sealed record AttemptSource(string? IpAddress, string? UserAgent, string? CorrelationId);

/// <summary>
/// The only place that verifies a password. 5 consecutive failures lock the e-mail for 15 minutes; login, change of the
/// own password, the manager override and wrong codes of the second factor (<see cref="SecondFactor"/>) count together (FR-01-016). The counter is keyed by the e-mail hash, so unknown
/// e-mails lock exactly like real accounts, and a hash is always verified so that response times match.
/// Lock order everywhere: <c>login_locks</c> row first, then the <c>users</c> row.
/// </summary>
internal static class Credentials
{
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public static readonly Error CurrentPasswordInvalid = new("IDENTITY.CURRENT_PASSWORD_INVALID", "The current password is incorrect.", ErrorKind.Validation);
    private static readonly string DummyHash = UserStore.Hasher.HashPassword(new object(), "dummy-password-for-timing-1");

    public static readonly Error Invalid = new("IDENTITY.INVALID_CREDENTIALS", "The e-mail or password is incorrect.", ErrorKind.Unauthenticated);

    private sealed record LockRow(DateTime? LockedUntil);

    /// <summary>
    /// Returns the active account of the e-mail when the password is right, otherwise <see cref="Invalid"/> or
    /// <c>IDENTITY.ACCOUNT_LOCKED</c>. The caller must commit in both cases (<see cref="IdentityDb.CommitAlwaysAsync"/>).
    /// </summary>
    public static async Task<Result<Account>> VerifyAsync(DbSession s, string email, string password, AttemptSource source, DateTime now)
    {
        var (account, locked) = await LockAsync(s, email, source, now);
        if (locked is not null)
        {
            return Result<Account>.Failure(locked);
        }

        var match = UserStore.Hasher.VerifyHashedPassword(new object(), account?.PasswordHash ?? DummyHash, password);
        if (match != PasswordVerificationResult.Failed && account is { Status: "Active" or "Locked" })
        {
            // With a second factor the password alone is no success: whoever knows it could otherwise try codes without end.
            if (!await SecondFactor.IsEnabledAsync(s, account.Id))
            {
                await ClearLockAsync(s, email);
            }

            if (account.Status == "Locked") // its time is over
            {
                await SetLockedUntilAsync(s, account.Id, null, now);
            }

            return Result<Account>.Success(match == PasswordVerificationResult.SuccessRehashNeeded ? await RehashAsync(s, account, password) : account);
        }

        return Result<Account>.Failure(await CountFailureAsync(s, email, account, source, "Failed", Invalid.Code, now) ?? Invalid);
    }

    /// <summary>
    /// Locks the failure counter and the account until the end of the transaction, so attempts for one e-mail come one after the other.
    /// The second value is the refusal while the e-mail is locked out.
    /// </summary>
    public static async Task<(Account? Account, Error? Locked)> LockAsync(DbSession s, string email, AttemptSource source, DateTime now)
    {
        var emailHash = TokenService.Hash(email);
        // One statement that creates or locks the row: between two of them the clean-up could delete it.
        var row = (await s.FirstAsync("INSERT INTO identity.login_locks AS l (email_hash) VALUES (@h) ON CONFLICT (email_hash) DO UPDATE SET failed_count = l.failed_count RETURNING locked_until",
            r => new LockRow(r.IsDBNull(0) ? null : r.GetDateTime(0)), ("h", emailHash)))!;
        var account = await FindForUpdateAsync(s, email);
        if (row.LockedUntil > now)
        {
            await RecordAsync(s, account?.Id, emailHash, source, "Locked", "IDENTITY.ACCOUNT_LOCKED", now);
            return (account, Locked(row.LockedUntil.Value - now));
        }

        return (account, null);
    }

    /// <summary>One more failure in a row, of the password or of the second factor; the fifth locks. Returns the refusal when it did.</summary>
    public static async Task<Error?> CountFailureAsync(DbSession s, string email, Account? account, AttemptSource source, string outcome, string failureCode, DateTime now)
    {
        var (emailHash, lockedUntil) = (TokenService.Hash(email), now.Add(LockoutDuration));
        var lockNow = await s.ScalarAsync<bool>("""
            UPDATE identity.login_locks SET failed_count = CASE WHEN failed_count + 1 >= @max THEN 0 ELSE failed_count + 1 END, locked_until = CASE WHEN failed_count + 1 >= @max THEN @u::timestamptz END
            WHERE email_hash = @h RETURNING locked_until IS NOT NULL
            """, ("max", MaxFailedAttempts), ("u", lockedUntil), ("h", emailHash));
        if (lockNow && account is { Status: "Active" or "Locked" })
        {
            await SetLockedUntilAsync(s, account.Id, lockedUntil, now);
            await s.AuditOwnAsync(account.OrganizationId, account.Id, "IDENTITY.ACCOUNT_LOCKED", source.CorrelationId, new { lockedUntil });
        }

        await RecordAsync(s, account?.Id, emailHash, source, lockNow ? "Locked" : outcome, lockNow ? "IDENTITY.ACCOUNT_LOCKED" : failureCode, now);
        return lockNow ? Locked(LockoutDuration) : null;
    }

    /// <summary>The hash was made with weaker parameters than today's; now that the password is known it can be renewed (FR-01-012).</summary>
    private static async Task<Account> RehashAsync(DbSession s, Account account, string password)
    {
        var hash = UserPasswords.Hash(password);
        await s.ExecuteAsync("UPDATE identity.users SET password_hash = @h WHERE id = @id", ("h", hash), ("id", account.Id));
        return account with { PasswordHash = hash };
    }

    public static bool Matches(string hash, string password)
        => UserStore.Hasher.VerifyHashedPassword(new object(), hash, password) != PasswordVerificationResult.Failed;

    public static Task<Account?> FindForUpdateAsync(DbSession s, string email) => FindAsync(s, "email = @key FOR UPDATE", email);

    /// <summary>Without a lock, to write to the user.</summary>
    public static Task<Account?> FindAsync(DbSession s, Guid userId) => FindAsync(s, "id = @key", userId);

    private static Task<Account?> FindAsync(DbSession s, string where, object key)
        => s.FirstAsync("SELECT id, organization_id, email, full_name, preferred_language, password_hash, status, must_change_password FROM identity.users WHERE " + where,
            r => new Account(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5), r.GetString(6), r.GetBoolean(7)),
            ("key", key));

    /// <summary>Forgets the failed attempts of an e-mail.</summary>
    public static Task ClearLockAsync(DbSession s, string email)
        => s.ExecuteAsync("UPDATE identity.login_locks SET failed_count = 0, locked_until = NULL WHERE email_hash = @h", ("h", TokenService.Hash(email)));

    /// <summary>Locks the user, or makes them active again when <paramref name="lockedUntil"/> is null.</summary>
    public static Task SetLockedUntilAsync(DbSession s, Guid userId, DateTime? lockedUntil, DateTime now)
        => s.ExecuteAsync("UPDATE identity.users SET status = @s, locked_until = @u, updated_at = @now WHERE id = @id",
            ("s", lockedUntil is null ? "Active" : "Locked"), ("u", lockedUntil), ("now", now), ("id", userId));

    public static Task RecordAsync(DbSession s, Guid? userId, string emailHash, AttemptSource source, string outcome, string? failureCode, DateTime now)
        => s.ExecuteAsync("""
            INSERT INTO identity.login_attempts (id, user_id, email_hash, ip_address, user_agent, outcome, failure_code, occurred_at)
            VALUES (@id, @user, @h, @ip, @ua, @outcome, @code, @now)
            """, ("id", Guid.CreateVersion7()), ("user", userId), ("h", emailHash), ("ip", source.IpAddress), ("ua", Truncate(source.UserAgent, 300)),
            ("outcome", outcome), ("code", failureCode), ("now", now));

    public static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];

    private static Error Locked(TimeSpan remaining)
    {
        var seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        return new Error("IDENTITY.ACCOUNT_LOCKED",
            string.Create(CultureInfo.InvariantCulture, $"Too many failed attempts. Try again later (retryAfterSeconds={seconds})."),
            ErrorKind.Locked,
            Extensions: new Dictionary<string, object?> { ["retryAfterSeconds"] = seconds });
    }
}
