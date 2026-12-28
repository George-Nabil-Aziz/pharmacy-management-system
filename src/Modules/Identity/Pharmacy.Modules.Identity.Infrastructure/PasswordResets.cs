using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Forgotten passwords (US-01-06) and resets by an administrator (US-01-12).</summary>
/// <param name="publicUrl">Address of the web application, for the links in e-mails.</param>
public sealed class PasswordResets(Db db, ISettingsReader settings, TimeProvider clock, string publicUrl)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(30);

    /// <summary>Sends a reset link when the e-mail belongs to an active or locked user; the caller cannot tell the difference.</summary>
    public Task<Result> ForgotAsync(string email, string? ipAddress, string correlationId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var account = await Credentials.FindForUpdateAsync(s, EmailAddress.Normalize(email));
            if (account is { Status: "Active" or "Locked" })
            {
                await SendLinkAsync(s, account, now, issuedBy: null, ipAddress);
                await s.AuditOwnAsync(account.OrganizationId, account.Id, "IDENTITY.PASSWORD_RESET_REQUESTED", correlationId, new { channel = "email" });
            }

            return Result.Success();
        }, cancellationToken);

    /// <summary>Sets a new password with the token of a reset link. Also ends a lockout and every session.</summary>
    public Task<Result> ResetAsync(string token, string newPassword, string correlationId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var email = await UserTokens.FindEmailAsync(s, UserTokens.PasswordReset, token, now);
            if (email is null)
            {
                return Result.Failure(UserTokens.Invalid);
            }

            await Credentials.ClearLockAsync(s, email);
            var account = await Credentials.FindForUpdateAsync(s, email);
            if (account is not { Status: "Active" or "Locked" } || !await UserTokens.ConsumeAsync(s, UserTokens.PasswordReset, token, now))
            {
                return Result.Failure(UserTokens.Invalid);
            }

            // A refusal rolls everything back, so the token can be used again with a better password.
            var refused = await UserPasswords.ChangeAsync(s, account.Id, email, account.PasswordHash, newPassword, "newPassword", now);
            if (refused is not null)
            {
                return Result.Failure(refused);
            }

            await Credentials.SetLockedUntilAsync(s, account.Id, null, now);
            await Sessions.RevokeAllAsync(s, account.Id, "PasswordReset", now);
            await s.AuditOwnAsync(account.OrganizationId, account.Id, "IDENTITY.PASSWORD_RESET_COMPLETED", correlationId, new { by = "self" });
            await IdentityEmails.QueuePasswordChangedAsync(s, account, now);
            return Result.Success();
        }, cancellationToken);

    /// <summary>
    /// Resets the password of another user. Mode <c>email</c> sends a link and returns no value; mode
    /// <c>temporaryPassword</c> returns a password to hand over. Both end every session of the user.
    /// </summary>
    public async Task<Result<string?>> ResetByAdministratorAsync(Actor actor, Guid userId, string? mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (mode is not ("email" or "temporaryPassword"))
        {
            return Result<string?>.Failure(Errors.Validation(("mode", "IDENTITY.RESET_MODE_INVALID")));
        }

        var discounts = await settings.DiscountCeilingAsync(actor, cancellationToken);
        return await db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var found = await UserAccess.LockManagedAsync(s, actor, userId, now, clearLoginLock: mode == "temporaryPassword");
            if (!found.IsSuccess || found.Value!.Status is not ("Active" or "Locked"))
            {
                return Result<string?>.Failure(found.Error ?? UserAccess.InvalidTransition);
            }

            if (mode == "temporaryPassword" && UserAccess.CheckTakeover(actor, found.Value, discounts) is { } refused)
            {
                return Result<string?>.Failure(refused);
            }

            var account = (await Credentials.FindForUpdateAsync(s, found.Value.Email))!;
            await Sessions.RevokeAllAsync(s, userId, "PasswordReset", now);
            if (mode == "email")
            {
                await s.ExecuteAsync("UPDATE identity.users SET security_stamp = @stamp, updated_at = @now WHERE id = @u", ("stamp", Guid.NewGuid()), ("now", now), ("u", userId));
                await SendLinkAsync(s, account, now, actor.UserId, null);
                await s.AuditAsync(actor, "IDENTITY.PASSWORD_RESET_REQUESTED", "User", userId, after: new { by = "administrator", mode });
                return Result<string?>.Success(null);
            }

            var password = UserPasswords.GenerateTemporary(account.Email);
            await UserPasswords.StoreAsync(s, userId, account.PasswordHash, password, mustChange: true, now);
            await UserTokens.InvalidateAsync(s, userId, UserTokens.PasswordReset, now);
            await Credentials.SetLockedUntilAsync(s, userId, null, now);
            await s.AuditAsync(actor, "IDENTITY.PASSWORD_RESET_COMPLETED", "User", userId, after: new { by = "administrator", mode });
            await IdentityEmails.QueuePasswordChangedAsync(s, account, now);
            return Result<string?>.Success(password);
        }, cancellationToken);
    }

    /// <summary>
    /// The way back in when the only Owner forgot the password or lost the authenticator, and no e-mail can be sent: a command on the server, not an endpoint
    /// (`reset-owner-password`). It only works for an Owner; everybody else is helped by the Owner. Returns the temporary password.
    /// </summary>
    public Task<Result<string>> ResetOwnerByOperatorAsync(string email, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var normalized = EmailAddress.Normalize(email);
            await Credentials.ClearLockAsync(s, normalized);
            var account = await Credentials.FindForUpdateAsync(s, normalized);
            if (account is not { Status: "Active" or "Locked" } || !await Owners.IsOwnerAsync(s, account.Id))
            {
                return Result<string>.Failure(new Error(UserAccess.NotFound.Code, "There is no active owner with this e-mail address.", ErrorKind.NotFound));
            }

            var password = UserPasswords.GenerateTemporary(account.Email);
            await UserPasswords.StoreAsync(s, account.Id, account.PasswordHash, password, mustChange: true, now);
            await UserTokens.InvalidateAsync(s, account.Id, UserTokens.PasswordReset, now);
            await Credentials.SetLockedUntilAsync(s, account.Id, null, now);
            await Sessions.RevokeAllAsync(s, account.Id, "PasswordReset", now);
            var mfaRemoved = await SecondFactor.RemoveAsync(s, account.Id); // the telephone may be lost, or the key of the server

            // Nobody is signed in here, so the entry belongs to the system.
            await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(account.OrganizationId, null, null, "IDENTITY.PASSWORD_RESET_COMPLETED", "User", account.Id,
                null, """{"by":"operator","mode":"temporaryPassword"}""", Guid.NewGuid().ToString("N")), s.Ct);
            if (mfaRemoved)
            {
                await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(account.OrganizationId, null, null, "IDENTITY.MFA_RESET", "User", account.Id,
                    null, """{"by":"operator"}""", Guid.NewGuid().ToString("N")), s.Ct);
                await IdentityEmails.QueueMfaRemovedAsync(s, account, now);
            }

            await IdentityEmails.QueuePasswordChangedAsync(s, account, now);
            return Result<string>.Success(password);
        }, cancellationToken);

    private async Task SendLinkAsync(DbSession s, Account account, DateTime now, Guid? issuedBy, string? ipAddress)
    {
        var token = await UserTokens.IssueAsync(s, account.OrganizationId, account.Id, UserTokens.PasswordReset, TokenLifetime, now, issuedBy, ipAddress);
        await IdentityEmails.QueuePasswordResetAsync(s, account, publicUrl, token, now);
    }
}
