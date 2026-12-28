using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <param name="Available">False when the server has no key for it (<see cref="MfaKey"/>).</param>
public sealed record MfaStatus(bool Available, bool Enabled, DateTime? EnabledAt, long RecoveryCodesLeft, bool RequiredByPolicy);

/// <param name="Secret">For typing it when the camera cannot read the QR code. Shown once.</param>
public sealed record MfaEnrollmentStarted(string Secret, string OtpauthUri);

public sealed record RecoveryCodes(IReadOnlyList<string> Codes);

/// <summary>
/// Turning two-step sign-in on and off (US-01-18, US-01-19). It always needs the password: otherwise whoever finds an open session could
/// lock its owner out with an authenticator of their own.
/// </summary>
public sealed class MfaEnrollment(Db db, MfaKey key, ISettingsReader settings, IOrganizationDirectory organizations, TimeProvider clock)
{
    private static readonly TimeSpan EnrollmentLifetime = TimeSpan.FromMinutes(15);
    private static readonly Error AlreadyEnabled = new("IDENTITY.MFA_ALREADY_ENABLED", "Two-step sign-in is already on.", ErrorKind.Conflict);
    private static readonly Error NotEnabled = new("IDENTITY.MFA_NOT_ENABLED", "Two-step sign-in is not on.", ErrorKind.Conflict);
    private static readonly Error RequiredByPolicy = new("IDENTITY.MFA_REQUIRED_BY_POLICY", "The pharmacy requires two-step sign-in for your role.", ErrorKind.Conflict);

    private sealed record Pending(byte[] Secret, DateTime CreatedAt);

    public async Task<MfaStatus> GetAsync(Actor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var required = await IsRequiredAsync(actor, ct);
        await using var s = await db.OpenAsync(ct);
        return await s.FirstAsync("SELECT confirmed_at, (SELECT count(*) FROM identity.mfa_recovery_codes c WHERE c.user_id = f.user_id AND c.used_at IS NULL) FROM identity.user_mfa_factors f WHERE user_id = @u AND confirmed_at IS NOT NULL",
            r => new MfaStatus(key.IsAvailable, true, r.GetDateTime(0), r.GetInt64(1), required), ("u", actor.UserId))
            ?? new MfaStatus(key.IsAvailable, false, null, 0, required);
    }

    /// <summary>A new secret. It does not count before <see cref="ConfirmAsync"/>; starting again replaces it.</summary>
    public async Task<Result<MfaEnrollmentStarted>> StartAsync(Actor actor, string? password, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!key.IsAvailable)
        {
            return Result<MfaEnrollmentStarted>.Failure(SecondFactor.NotAvailable);
        }

        var issuer = await organizations.GetNameAsync(actor.OrganizationId, ct) ?? "Pharmacy";
        return await db.CommitAlwaysAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var verified = await VerifyPasswordAsync(s, actor, password, now);
            if (!verified.IsSuccess)
            {
                return Result<MfaEnrollmentStarted>.Failure(verified.Error!);
            }

            var (account, secret) = (verified.Value!, Totp.CreateSecret());
            return await s.ExecuteAsync("""
                INSERT INTO identity.user_mfa_factors AS f (user_id, organization_id, encrypted_secret, created_at) VALUES (@u, @o, @secret, @now)
                ON CONFLICT (user_id) DO UPDATE SET encrypted_secret = EXCLUDED.encrypted_secret, created_at = EXCLUDED.created_at WHERE f.confirmed_at IS NULL
                """, ("u", account.Id), ("o", account.OrganizationId), ("secret", key.Encrypt(secret, account.Id)), ("now", now)) == 0
                ? Result<MfaEnrollmentStarted>.Failure(AlreadyEnabled)
                : Result<MfaEnrollmentStarted>.Success(new MfaEnrollmentStarted(Base32.Encode(secret), Totp.Uri(issuer, account.Email, secret)));
        }, ct);
    }

    /// <summary>The first code proves that the authenticator works. The other sessions end, because they were opened with a password alone.</summary>
    public Task<Result<RecoveryCodes>> ConfirmAsync(Actor actor, string? code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;

            // The sign-in locks the user too: it either sees the new factor, or its session is among those that end here.
            var account = (await Credentials.FindForUpdateAsync(s, (await Credentials.FindAsync(s, actor.UserId))!.Email))!;
            if (await SecondFactor.IsEnabledAsync(s, actor.UserId))
            {
                return Result<RecoveryCodes>.Failure(AlreadyEnabled);
            }

            var pending = await s.FirstAsync("SELECT encrypted_secret, created_at FROM identity.user_mfa_factors WHERE user_id = @u FOR UPDATE",
                r => new Pending(r.GetFieldValue<byte[]>(0), r.GetDateTime(1)), ("u", actor.UserId));
            if (pending is null || now - pending.CreatedAt > EnrollmentLifetime || key.Decrypt(pending.Secret, actor.UserId) is not { } secret
                || Totp.FindStep(secret, code?.Trim() ?? "", new DateTimeOffset(now, TimeSpan.Zero), null) is not { } step)
            {
                return Result<RecoveryCodes>.Failure(SecondFactor.CodeInvalid);
            }

            await s.ExecuteAsync("UPDATE identity.user_mfa_factors SET confirmed_at = @now, last_used_step = @step WHERE user_id = @u", ("now", now), ("step", step), ("u", actor.UserId));
            var codes = await SecondFactor.ReplaceRecoveryCodesAsync(s, key, account, now);
            var revokedSessions = await Sessions.RevokeAllAsync(s, actor.UserId, "MfaEnabled", now, except: actor.SessionId);
            await s.AuditAsync(actor, "IDENTITY.MFA_ENABLED", "User", actor.UserId, after: new { revokedSessions });
            return Result<RecoveryCodes>.Success(new RecoveryCodes(codes));
        }, ct);
    }

    public Task<Result<RecoveryCodes>> RegenerateRecoveryCodesAsync(Actor actor, string? password, string? code, CancellationToken ct)
        => WithBothFactorsAsync(actor, password, code, async (s, account, now) =>
        {
            var codes = await SecondFactor.ReplaceRecoveryCodesAsync(s, key, account, now);
            await s.AuditAsync(actor, "IDENTITY.MFA_RECOVERY_CODES_REPLACED", "User", actor.UserId);
            return new RecoveryCodes(codes);
        }, ct);

    public async Task<Result> DisableAsync(Actor actor, string? password, string? code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (await IsRequiredAsync(actor, ct))
        {
            return Result.Failure(RequiredByPolicy);
        }

        var disabled = await WithBothFactorsAsync(actor, password, code, async (s, account, now) =>
        {
            await SecondFactor.RemoveAsync(s, actor.UserId);
            await s.AuditAsync(actor, "IDENTITY.MFA_DISABLED", "User", actor.UserId);
            await IdentityEmails.QueueMfaRemovedAsync(s, account, now);
            return true;
        }, ct);
        return disabled.IsSuccess ? Result.Success() : Result.Failure(disabled.Error!);
    }

    /// <summary>For somebody who lost the telephone and the recovery codes. Needs the right to give out passwords, over a user the actor could also appoint.</summary>
    public async Task<Result> ResetAsync(Actor actor, Guid userId, CancellationToken ct)
    {
        var discounts = await settings.DiscountCeilingAsync(actor, ct);
        return await db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var found = await UserAccess.LockManagedAsync(s, actor, userId, now);
            if ((found.Error ?? UserAccess.CheckTakeover(actor, found.Value!, discounts)) is { } refused)
            {
                return Result.Failure(refused);
            }

            if (await SecondFactor.RemoveAsync(s, userId))
            {
                var revokedSessions = await Sessions.RevokeAllAsync(s, userId, "MfaReset", now);
                await s.AuditAsync(actor, "IDENTITY.MFA_RESET", "User", userId, after: new { by = "administrator", revokedSessions });
                await IdentityEmails.QueueMfaRemovedAsync(s, (await Credentials.FindAsync(s, userId))!, now);
            }

            return Result.Success();
        }, ct);
    }

    private async Task<bool> IsRequiredAsync(Actor actor, CancellationToken ct)
        => actor.MfaExpected && await settings.GetAsync(PharmacySettings.RequireMfaForOwnerAndManager, actor.OrganizationId, null, ct);

    private Task<Result<T>> WithBothFactorsAsync<T>(Actor actor, string? password, string? code, Func<DbSession, Account, DateTime, Task<T>> change, CancellationToken ct)
        => db.CommitAlwaysAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var verified = await VerifyPasswordAsync(s, actor, password, now);
            if (!verified.IsSuccess)
            {
                return Result<T>.Failure(verified.Error!);
            }

            if (!await SecondFactor.IsEnabledAsync(s, actor.UserId))
            {
                return Result<T>.Failure(NotEnabled);
            }

            var accepted = await SecondFactor.VerifyAsync(s, key, verified.Value!, code, Source(actor), now);
            return accepted.IsSuccess ? Result<T>.Success(await change(s, verified.Value!, now)) : Result<T>.Failure(accepted.Error!);
        }, ct);

    private static async Task<Result<Account>> VerifyPasswordAsync(DbSession s, Actor actor, string? password, DateTime now)
    {
        var verified = await Credentials.VerifyAsync(s, (await Credentials.FindAsync(s, actor.UserId))!.Email, password ?? "", Source(actor), now);
        return verified.Error == Credentials.Invalid ? Result<Account>.Failure(Credentials.CurrentPasswordInvalid) : verified;
    }

    private static AttemptSource Source(Actor actor) => new(null, null, actor.CorrelationId);
}
