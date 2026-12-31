using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Proves that an e-mail address belongs to its user, before notifications are sent to it (US-10-15). The links of an invitation and of a
/// forgotten password prove it too (<see cref="UserTokens.ConsumeAsync"/>).
/// </summary>
/// <param name="publicUrl">Address of the web application, for the link in the e-mail.</param>
public sealed class EmailConfirmations(Db db, TimeProvider clock, string publicUrl)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(24);

    /// <summary>Sends a link to the user's own address. Does nothing when it is confirmed already.</summary>
    public Task<Result> SendAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var email = await s.ScalarAsync<string>("SELECT email FROM identity.users WHERE organization_id = @o AND id = @u AND email_confirmed_at IS NULL", ("o", actor.OrganizationId), ("u", actor.UserId));
            if (email is not null && await Credentials.FindForUpdateAsync(s, email) is { } account)
            {
                var token = await UserTokens.IssueAsync(s, account.OrganizationId, account.Id, UserTokens.EmailConfirmation, TokenLifetime, now);
                await IdentityEmails.QueueConfirmationAsync(s, account, publicUrl, token, now);
            }

            return Result.Success();
        }, cancellationToken);
    }

    public Task<Result> ConfirmAsync(string token, CancellationToken cancellationToken)
        => db.TransactAsync(async s => await UserTokens.ConsumeAsync(s, UserTokens.EmailConfirmation, token, clock.GetUtcNow().UtcDateTime) ? Result.Success() : Result.Failure(UserTokens.Invalid), cancellationToken);
}
