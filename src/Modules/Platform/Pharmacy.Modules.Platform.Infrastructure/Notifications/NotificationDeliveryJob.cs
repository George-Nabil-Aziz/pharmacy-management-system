using System.Globalization;
using Microsoft.Extensions.Configuration;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Email;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

/// <summary>
/// Queues the e-mails of notifications and makes the daily digests (US-10-15). The request that causes a notification only marks its
/// recipients, so it never waits for this. Each recipient is marked as done in the transaction that writes the e-mail or the digest.
/// </summary>
public sealed class NotificationDeliveryJob(
    Db db, IOrganizationDirectory organizations, IBranchDirectory branches, IUserDirectory users, IUserContacts contacts, ISettingsReader settings, IDomainEventPublisher events, IConfiguration configuration, EmailOptions mail, TimeProvider clock) : IBackgroundJob
{
    private const int BatchSize = 200;

    private readonly string _publicUrl = configuration["App:PublicUrl"] ?? "";

    /// <param name="Date">The local date of the digest; there is one for each.</param>
    /// <param name="At">It has everything that came until then.</param>
    private sealed record Due(DateOnly Date, DateTimeOffset At);

    private sealed record Item(Guid NotificationId, Guid UserId, string Type, Guid? BranchId, string? Permission, bool Wanted);

    public string Name => "platform.notification-delivery";

    public TimeSpan Interval => TimeSpan.Zero; // every tick of the job host

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        foreach (var organizationId in await organizations.ListIdsAsync(cancellationToken))
        {
            List<(Guid User, bool Digest)> open;
            await using (var s = await db.OpenAsync(cancellationToken))
            {
                open = await s.QueryAsync("SELECT DISTINCT user_id, waits_for_digest FROM platform.notification_recipients WHERE organization_id = @o AND (waits_for_digest OR wants_email)", r => (r.GetGuid(0), r.GetBoolean(1)), ("o", organizationId));
            }

            if (open.Count == 0)
            {
                continue;
            }

            var active = (await users.ListAsync(organizationId, null, cancellationToken)).Where(u => u.IsActive).ToDictionary(u => u.Id);
            // Without a mail server they would pile up, and all go out on the day somebody configures one.
            var emailsOn = mail.SmtpHost is { Length: > 0 } && await settings.GetAsync(PharmacySettings.EmailNotificationsEnabled, organizationId, null, cancellationToken);
            if (open.Exists(o => !o.Digest))
            {
                while (await SendImmediateAsync(organizationId, active, emailsOn, cancellationToken) == BatchSize)
                {
                }
            }

            var due = await DueAsync(organizationId, [.. open.Where(o => o.Digest && active.ContainsKey(o.User)).Select(o => active[o.User])], cancellationToken);
            foreach (var (user, last) in due)
            {
                await MakeDigestAsync(organizationId, user, last, emailsOn, cancellationToken);
            }
        }
    }

    /// <summary>One e-mail for each notification that its recipient has not read in the meantime. While e-mails are off they are forgotten and not kept for later.</summary>
    private async Task<int> SendImmediateAsync(Guid organizationId, Dictionary<Guid, UserInfo> active, bool emailsOn, CancellationToken ct)
    {
        var count = 0;
        await db.TransactAsync(async s =>
        {
            var items = await TakeAsync(s, "r.wants_email AND NOT r.waits_for_digest", "wants_email = false", ("o", organizationId), ("n", BatchSize));
            count = items.Count;
            foreach (var (contact, wanted) in emailsOn ? await WantedAsync(s, organizationId, items.FindAll(i => i.Wanted && active.TryGetValue(i.UserId, out var user) && Sees(user, i)), ct) : [])
            {
                foreach (var item in wanted)
                {
                    await NotificationEmails.QueueAsync(s, organizationId, contact, NotificationRoutes.All[item.Type], _publicUrl, clock.GetUtcNow().UtcDateTime);
                }
            }

            return Result.Success();
        }, ct);
        return count;
    }

    /// <summary>
    /// Everything that came until the time of the digest, also when the server was off for days. What comes later waits for the next one. No
    /// digest without an item (FR-10-035).
    /// </summary>
    private Task<Result> MakeDigestAsync(Guid organizationId, UserInfo user, Due due, bool emailsOn, CancellationToken ct) => db.TransactAsync(async s =>
    {
        // One digest for each local date, also when two servers work for a moment, an item is committed late, or somebody chooses a later time. This
        // is known before anything is taken: the items of a digest that is not made would be lost.
        string Key(DateOnly date) => $"{user.Id}:{date.ToString("O", CultureInfo.InvariantCulture)}";
        await s.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@key, 0))", ("key", $"digest:{user.Id}"));
        if (await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM platform.notifications WHERE organization_id = @o AND type = @t AND event_key BETWEEN @first AND @last)",
            ("o", organizationId), ("t", NotificationType.Digest), ("first", Key(due.Date)), ("last", Key(DateOnly.MaxValue))))
        {
            return Result.Success();
        }

        var digest = Guid.CreateVersion7();
        var items = await TakeAsync(s, "r.user_id = @u AND r.waits_for_digest AND r.created_at <= @due", "waits_for_digest = false, wants_email = false", ("o", organizationId), ("u", user.Id), ("due", due.At), ("n", int.MaxValue));
        var seen = items.FindAll(i => Sees(user, i)); // the others stay hidden, as everything that the user may not see any more (R-6)
        if (seen.Count == 0)
        {
            return Result.Success();
        }

        await s.ExecuteAsync("UPDATE platform.notification_recipients SET digest_id = @d WHERE organization_id = @o AND user_id = @u AND notification_id = ANY(@ids)",
            ("d", digest), ("o", organizationId), ("u", user.Id), ("ids", seen.Select(i => i.NotificationId).ToArray()));
        await events.PublishAsync(new NotificationRequested(s.Transaction!, organizationId, null, NotificationType.Digest, new Dictionary<string, object?>
        {
            ["itemCount"] = seen.Count,
            ["types"] = ByType(seen).Select(t => new { type = t.Route.Type, count = t.Count }),
        }, "NotificationDigest", digest, RecipientUserId: user.Id, EventKey: Key(due.Date)), s.Ct);
        foreach (var (contact, wanted) in emailsOn ? await WantedAsync(s, organizationId, seen.FindAll(i => i.Wanted), ct) : [])
        {
            await NotificationEmails.QueueDigestAsync(s, organizationId, contact, ByType(wanted), digest, _publicUrl, clock.GetUtcNow().UtcDateTime);
        }

        return Result.Success();
    }, ct);

    private static bool Sees(UserInfo user, Item item) => NotificationAccess.Of(user).Sees(item.BranchId, item.Type, item.Permission);

    private static List<(NotificationRoute Route, int Count)> ByType(List<Item> items) => [.. items.GroupBy(i => i.Type).Select(g => (NotificationRoutes.All[g.Key], g.Count())).OrderByDescending(t => t.Item2).ThenBy(t => t.Item1.Type, StringComparer.Ordinal)];

    /// <summary>Marks the chosen recipients as done and returns them. Wanted: by e-mail, and not read in the meantime.</summary>
    private static Task<List<Item>> TakeAsync(DbSession s, string where, string change, params (string, object?)[] parameters) => s.QueryAsync($"""
        WITH taken AS (SELECT r.notification_id, r.user_id, r.wants_email AND r.status = 'Unread' AS wanted FROM platform.notification_recipients r WHERE r.organization_id = @o AND {where} ORDER BY r.created_at LIMIT @n FOR UPDATE SKIP LOCKED),
            done AS (UPDATE platform.notification_recipients r SET {change} FROM taken t WHERE r.notification_id = t.notification_id AND r.user_id = t.user_id)
        SELECT t.notification_id, t.user_id, n.type, n.branch_id, n.permission, t.wanted FROM taken t JOIN platform.notifications n ON n.id = t.notification_id ORDER BY n.created_at, n.id
        """, r => new Item(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), parameters);

    /// <summary>The items of each user with a confirmed address, without the types that the user does not want by e-mail.</summary>
    private async Task<List<(UserContact Contact, List<Item> Items)>> WantedAsync(DbSession s, Guid organizationId, List<Item> items, CancellationToken ct)
    {
        var people = items.Select(i => i.UserId).Distinct().ToArray();
        var refused = (await s.QueryAsync("SELECT user_id, type FROM platform.notification_email_opt_outs WHERE organization_id = @o AND user_id = ANY(@u)", r => (r.GetGuid(0), r.GetString(1)), ("o", organizationId), ("u", people))).ToHashSet();
        return [.. (await contacts.ListAsync(organizationId, people, s.Transaction, ct)).Where(c => c.IsConfirmed)
            .Select(c => (Contact: c, Items: items.FindAll(i => i.UserId == c.UserId && !refused.Contains((i.UserId, i.Type))))).Where(c => c.Items.Count > 0)];
    }

    /// <summary>The last planned time of each user's digest: that of their only branch, or else that of the organization.</summary>
    private async Task<List<(UserInfo User, Due Last)>> DueAsync(Guid organizationId, List<UserInfo> people, CancellationToken ct)
    {
        if (people.Count == 0 || await branches.ListAsync(organizationId, ct) is not { Count: > 0 } all)
        {
            return [];
        }

        var due = new List<(UserInfo, Due)>();
        foreach (var group in people.GroupBy(u => u.OnlyBranch(all)))
        {
            var time = TimeOnly.ParseExact(await settings.GetAsync(PharmacySettings.DigestLocalTime, organizationId, group.Key, ct), "HH:mm", CultureInfo.InvariantCulture);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(all.FirstOrDefault(b => b.Id == group.Key)?.TimeZone ?? all[0].TimeZone);
            var now = clock.GetUtcNow();
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
            var last = new Due(today, InstantOf(today.ToDateTime(time), zone));
            last = last.At > now ? new Due(today.AddDays(-1), InstantOf(today.AddDays(-1).ToDateTime(time), zone)) : last;
            due.AddRange(group.Select(u => (u, last)));
        }

        return due;
    }

    /// <summary>When the clocks change: the first of two equal times, and for a time that does not exist as much later as the clocks move.</summary>
    private static DateTimeOffset InstantOf(DateTime local, TimeZoneInfo zone)
        => new DateTimeOffset(local, zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local)).ToUniversalTime();
}
