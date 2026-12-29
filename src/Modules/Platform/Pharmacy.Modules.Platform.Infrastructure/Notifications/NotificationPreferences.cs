using System.Security.Cryptography;
using System.Text;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Email;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

public sealed record EmailChoice(string Type, bool EmailOptOut);

/// <param name="EmailConfirmed">Nothing is sent to an address that was not confirmed.</param>
/// <param name="EmailEnabled">Whether the pharmacy sends notifications by e-mail at all: the setting is on and there is a mail server.</param>
/// <param name="Items">The types that this user may receive today. A type is only sent by e-mail when a rule says so, too.</param>
public sealed record NotificationPreferencesView(string Email, bool EmailConfirmed, bool EmailEnabled, IReadOnlyList<EmailChoice> Items, string Etag);

/// <param name="EmailOptOuts">All types that are not wanted by e-mail.</param>
public sealed record NotificationPreferencesInput(IReadOnlyList<string>? EmailOptOuts);

/// <summary>Which notifications the signed-in user does not want by e-mail (US-10-15).</summary>
public sealed class NotificationPreferences(Db db, IUserContacts contacts, ISettingsReader settings, EmailOptions mail, TimeProvider clock)
{
    public async Task<NotificationPreferencesView> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var contact = (await contacts.ListAsync(actor.OrganizationId, [actor.UserId], null, cancellationToken)).Single();
        var enabled = mail.SmtpHost is { Length: > 0 } && await settings.GetAsync(PharmacySettings.EmailNotificationsEnabled, actor.OrganizationId, null, cancellationToken);
        await using var s = await db.OpenAsync(cancellationToken);
        var refused = await RefusedAsync(s, actor);
        return new NotificationPreferencesView(contact.Email, contact.IsConfirmed, enabled, [.. TypesOf(actor).Select(t => new EmailChoice(t, refused.Contains(t)))], TagOf(refused));
    }

    public async Task<Result<NotificationPreferencesView>> SetAsync(Actor actor, NotificationPreferencesInput input, string ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (input.EmailOptOuts is not { } wanted)
        {
            return Result<NotificationPreferencesView>.Failure(Errors.Validation(("emailOptOuts", "COMMON.REQUIRED")));
        }

        if (wanted.Any(t => t is null || !NotificationRoutes.All.TryGetValue(t, out var route) || !route.IsConfigurable))
        {
            return Result<NotificationPreferencesView>.Failure(NotificationRules.UnknownType);
        }

        var changed = await db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", ("key", $"notification-preferences:{actor.UserId}"));
            if (TagOf(await RefusedAsync(s, actor)) != ifMatch)
            {
                return Result.Failure(Errors.Concurrency);
            }

            // A choice about a type that the user may not receive at the moment is not on the page, and stays.
            await s.ExecuteAsync("DELETE FROM platform.notification_email_opt_outs WHERE organization_id = @o AND user_id = @u AND type = ANY(@shown) AND NOT type = ANY(@wanted)",
                ("o", actor.OrganizationId), ("u", actor.UserId), ("shown", TypesOf(actor).ToArray()), ("wanted", wanted.ToArray()));
            await s.ExecuteAsync("INSERT INTO platform.notification_email_opt_outs (organization_id, user_id, type, created_at) SELECT @o, @u, t, @now FROM unnest(@wanted) t ON CONFLICT (user_id, type) DO NOTHING",
                ("o", actor.OrganizationId), ("u", actor.UserId), ("now", clock.GetUtcNow()), ("wanted", wanted.ToArray()));
            return Result.Success();
        }, cancellationToken);
        return changed.IsSuccess ? Result<NotificationPreferencesView>.Success(await GetAsync(actor, cancellationToken)) : Result<NotificationPreferencesView>.Failure(changed.Error!);
    }

    private static IEnumerable<string> TypesOf(Actor actor) => NotificationRoutes.All.Values.Where(r => r.IsConfigurable && actor.Permissions.Any(r.Accepts)).Select(r => r.Type);

    private static Task<List<string>> RefusedAsync(DbSession s, Actor actor)
        => s.QueryAsync("SELECT type FROM platform.notification_email_opt_outs WHERE organization_id = @o AND user_id = @u ORDER BY type", r => r.GetString(0), ("o", actor.OrganizationId), ("u", actor.UserId));

    private static string TagOf(List<string> refused) => $"\"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(',', refused))))[..16]}\"";
}
