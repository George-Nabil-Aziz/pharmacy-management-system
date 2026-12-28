using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// The only place that checks a code of an authenticator or a recovery code. Call it after <see cref="Credentials.VerifyAsync"/> in the
/// same transaction, or after <see cref="Credentials.LockAsync"/>: both hold the row of the failure counter, so two requests with one
/// code come one after the other and only the first is accepted.
/// </summary>
internal static class SecondFactor
{
    public static readonly Error CodeInvalid = new("IDENTITY.MFA_CODE_INVALID", "The code is wrong or was already used.", ErrorKind.Validation);

    /// <summary>The key of the server is missing or another one. Never treated as "no second factor".</summary>
    public static readonly Error NotAvailable = new("IDENTITY.MFA_NOT_AVAILABLE", "Two-step sign-in is not set up on this server.", ErrorKind.Unavailable);

    private sealed record Factor(byte[] Secret, long? LastUsedStep);

    public static Task<bool> IsEnabledAsync(DbSession s, Guid userId)
        => s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM identity.user_mfa_factors WHERE user_id = @u AND confirmed_at IS NOT NULL)", ("u", userId));

    /// <summary>
    /// Accepts a code of six digits or an unused recovery code, once. A wrong one counts like a wrong password (FR-01-042). The caller must
    /// commit in both cases.
    /// </summary>
    public static async Task<Result> VerifyAsync(DbSession s, MfaKey key, Account account, string? code, AttemptSource source, DateTime now)
    {
        var factor = await s.FirstAsync("SELECT encrypted_secret, last_used_step FROM identity.user_mfa_factors WHERE user_id = @u AND confirmed_at IS NOT NULL FOR UPDATE",
            r => new Factor(r.GetFieldValue<byte[]>(0), r.IsDBNull(1) ? null : r.GetInt64(1)), ("u", account.Id));
        if (factor is null)
        {
            return Result.Failure(CodeInvalid);
        }

        if (key.Decrypt(factor.Secret, account.Id) is not { } secret)
        {
            return Result.Failure(NotAvailable);
        }

        var text = code?.Trim() ?? "";
        if (await UseAsync(s, key, account, text, secret, factor.LastUsedStep, source, now))
        {
            await Credentials.ClearLockAsync(s, account.Email);
            return Result.Success();
        }

        var locked = await Credentials.CountFailureAsync(s, account.Email, account, source, "MfaFailed", CodeInvalid.Code, now);
        return Result.Failure(locked ?? CodeInvalid);
    }

    private static async Task<bool> UseAsync(DbSession s, MfaKey key, Account account, string text, byte[] secret, long? lastUsedStep, AttemptSource source, DateTime now)
    {
        if (Totp.IsCode(text))
        {
            if (Totp.FindStep(secret, text, new DateTimeOffset(now, TimeSpan.Zero), lastUsedStep) is not { } step)
            {
                return false;
            }

            await s.ExecuteAsync("UPDATE identity.user_mfa_factors SET last_used_step = @step WHERE user_id = @u", ("step", step), ("u", account.Id));
            return true;
        }

        if (RecoveryCode.Normalize(text) is not { } recovery
            || await s.ExecuteAsync("UPDATE identity.mfa_recovery_codes SET used_at = @now WHERE user_id = @u AND code_hash = @h AND used_at IS NULL",
                ("now", now), ("u", account.Id), ("h", key.HashRecoveryCode(recovery))) == 0)
        {
            return false;
        }

        var left = await s.ScalarAsync<long>("SELECT count(*) FROM identity.mfa_recovery_codes WHERE user_id = @u AND used_at IS NULL", ("u", account.Id));
        await s.AuditOwnAsync(account.OrganizationId, account.Id, "IDENTITY.MFA_RECOVERY_CODE_USED", source.CorrelationId, new { recoveryCodesLeft = left });
        return true;
    }

    /// <summary>Replaces the recovery codes and returns the new ones, which exist in clear only in this answer.</summary>
    public static async Task<IReadOnlyList<string>> ReplaceRecoveryCodesAsync(DbSession s, MfaKey key, Account account, DateTime now)
    {
        var codes = RecoveryCode.CreateSet();
        await s.ExecuteAsync("DELETE FROM identity.mfa_recovery_codes WHERE user_id = @u", ("u", account.Id));
        await s.ExecuteAsync("INSERT INTO identity.mfa_recovery_codes (id, organization_id, user_id, code_hash, created_at) SELECT gen_random_uuid(), @o, @u, h, @now FROM unnest(@h) h",
            ("o", account.OrganizationId), ("u", account.Id), ("now", now), ("h", codes.Select(c => key.HashRecoveryCode(RecoveryCode.Normalize(c)!)).ToArray()));
        return codes;
    }

    /// <summary>Removes the factor with its recovery codes and ends open sign-ins. False when there was none.</summary>
    public static async Task<bool> RemoveAsync(DbSession s, Guid userId)
    {
        await s.ExecuteAsync("DELETE FROM identity.mfa_challenges WHERE user_id = @u", ("u", userId));
        return await s.ExecuteAsync("DELETE FROM identity.user_mfa_factors WHERE user_id = @u", ("u", userId)) > 0;
    }
}
