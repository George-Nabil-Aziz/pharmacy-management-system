using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record InvitedUser(Guid Id, string Status);

/// <param name="Email">Masked: a link in the wrong hands must not reveal the address.</param>
public sealed record InvitationInfo(string Email, string? OrganizationName);

/// <summary>Inviting a user, who then chooses their own password (US-01-11).</summary>
/// <param name="publicUrl">Address of the web application, for the link in the e-mail.</param>
public sealed class Invitations(Db db, UserCreation creation, IOrganizationDirectory organizations, TimeProvider clock, string publicUrl)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(72);

    public async Task<Result<InvitedUser>> InviteAsync(Actor actor, NewUser request, CancellationToken cancellationToken)
    {
        var ceiling = await creation.CeilingAsync(actor, cancellationToken);
        return await db.TransactAsync(async s =>
        {
            var created = await creation.InsertAsync(s, actor, request, "Invited", temporaryPassword: null, ceiling);
            if (!created.IsSuccess)
            {
                return Result<InvitedUser>.Failure(created.Error!);
            }

            await SendAsync(s, actor, created.Value!);
            return Result<InvitedUser>.Success(new InvitedUser(created.Value!.Id, "Invited"));
        }, cancellationToken);
    }

    /// <summary>Sends a new link; the previous one stops working.</summary>
    public Task<Result> ResendAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var user = await LockInvitedAsync(s, actor, userId);
            if (!user.IsSuccess)
            {
                return user;
            }

            await SendAsync(s, actor, (await Credentials.FindForUpdateAsync(s, user.Value!.Email))!);
            await s.AuditAsync(actor, "IDENTITY.INVITATION_RESENT", "User", userId);
            return Result.Success();
        }, cancellationToken);

    /// <summary>Withdraws the invitation: the link stops working and the user is deactivated.</summary>
    public Task<Result> RevokeAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var user = await LockInvitedAsync(s, actor, userId);
            if (!user.IsSuccess)
            {
                return user;
            }

            await UserStatus.DeactivateAsync(s, actor, userId, "Invitation revoked", clock.GetUtcNow().UtcDateTime);
            return Result.Success();
        }, cancellationToken);

    public Task<Result<InvitationInfo>> ValidateAsync(string token, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var account = await FindInvitedAsync(s, token);
            return account is null
                ? Result<InvitationInfo>.Failure(UserTokens.Invalid)
                : Result<InvitationInfo>.Success(new InvitationInfo($"{account.Email[0]}***{account.Email[account.Email.IndexOf('@', StringComparison.Ordinal)..]}",
                    await organizations.GetNameAsync(account.OrganizationId, s.Ct)));
        }, cancellationToken);

    /// <summary>Sets the password and activates the user.</summary>
    public Task<Result> AcceptAsync(string token, string password, string correlationId, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var account = await FindInvitedAsync(s, token);
            if (account is null || !await UserTokens.ConsumeAsync(s, UserTokens.Invitation, token, now))
            {
                return Result.Failure(UserTokens.Invalid);
            }

            // A refusal rolls everything back, so the link can be used again with a better password.
            var refused = await UserPasswords.ChangeAsync(s, account.Id, account.Email, null, password, "password", now);
            if (refused is not null)
            {
                return Result.Failure(refused);
            }

            await Credentials.SetLockedUntilAsync(s, account.Id, null, now); // Active
            await s.AuditOwnAsync(account.OrganizationId, account.Id, "IDENTITY.USER_ACTIVATED", correlationId);
            return Result.Success();
        }, cancellationToken);

    /// <summary>The invited user a usable link belongs to, locked until the end of the transaction.</summary>
    private async Task<Account?> FindInvitedAsync(DbSession s, string token)
    {
        var email = await UserTokens.FindEmailAsync(s, UserTokens.Invitation, token, clock.GetUtcNow().UtcDateTime);
        if (email is null)
        {
            return null;
        }

        await Credentials.ClearLockAsync(s, email);
        return await Credentials.FindForUpdateAsync(s, email) is { Status: "Invited" } account ? account : null;
    }

    private async Task<Result<UserDetails>> LockInvitedAsync(DbSession s, Actor actor, Guid userId)
    {
        var user = await UserAccess.LockManagedAsync(s, actor, userId, clock.GetUtcNow().UtcDateTime);
        return user.IsSuccess && user.Value!.Status != "Invited" ? Result<UserDetails>.Failure(UserAccess.InvalidTransition) : user;
    }

    private async Task SendAsync(DbSession s, Actor actor, Account account)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var token = await UserTokens.IssueAsync(s, account.OrganizationId, account.Id, UserTokens.Invitation, TokenLifetime, now, actor.UserId);
        await IdentityEmails.QueueInvitationAsync(s, account, await organizations.GetNameAsync(account.OrganizationId, s.Ct), publicUrl, token, now);
    }
}
