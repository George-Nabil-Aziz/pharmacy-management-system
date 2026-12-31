using System.Text.Json;
using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Platform.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Live;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

/// <summary>Stores a requested notification for every user who should see it, in the publisher's transaction (US-10-08).</summary>
public sealed partial class NotificationWriter(IUserDirectory users, NotificationPush push, TimeProvider clock, ILogger<NotificationWriter> logger) : IDomainEventSubscriber<NotificationRequested>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task HandleAsync(NotificationRequested domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        var e = domainEvent;
        if (!NotificationRoutes.All.TryGetValue(e.Type, out var route))
        {
            throw new ArgumentException($"Unknown notification type '{e.Type}'.", nameof(domainEvent));
        }

        if (e.Parameters.Keys.Except(route.Parameters).FirstOrDefault() is { } unexpected)
        {
            throw new ArgumentException($"Notification type '{e.Type}' has no parameter '{unexpected}'.", nameof(domainEvent));
        }

        var permission = e.Permission ?? route.Permission;
        if (!route.Accepts(permission))
        {
            throw new ArgumentException($"Notification type '{e.Type}' does not know the permission '{permission}'.", nameof(domainEvent));
        }

        var s = DbSession.Join(e.Transaction, cancellationToken);
        var rule = await NotificationRules.EffectiveAsync(s, e.OrganizationId, e.BranchId, route);
        if (rule is { Enabled: false })
        {
            return; // before the keys below, so that the next event is told as soon as the rule is on again
        }

        var now = clock.GetUtcNow();
        // A time in the future comes from a clock that was wrong then, and must not silence the notification until that moment. Less than an
        // hour is another request at the same time or a small correction of the clock.
        if (e.DedupKey is not null && await s.ExecuteAsync("""
            INSERT INTO platform.notification_dedup AS d (organization_id, dedup_key, last_created_at) VALUES (@o, @k, @now)
            ON CONFLICT (organization_id, dedup_key) DO UPDATE SET last_created_at = @now WHERE d.last_created_at <= @now - interval '24 hours' OR d.last_created_at > @now + interval '1 hour'
            """, ("o", e.OrganizationId), ("k", e.DedupKey), ("now", now)) == 0)
        {
            return;
        }

        var id = Guid.CreateVersion7();
        if (await s.ExecuteAsync("""
            INSERT INTO platform.notifications (id, organization_id, branch_id, type, parameters, entity_type, entity_id, event_key, permission, created_at)
            VALUES (@id, @o, @b, @t, @p::jsonb, @et, @ei, @key, @permission, @now) ON CONFLICT (organization_id, type, event_key) DO NOTHING
            """, ("id", id), ("o", e.OrganizationId), ("b", e.BranchId), ("t", e.Type), ("p", JsonSerializer.Serialize(e.Parameters, Json)), ("et", e.EntityType), ("ei", e.EntityId), ("key", e.EventKey), ("permission", e.Permission), ("now", now)) == 0)
        {
            return; // this event was told before (FR-10-027)
        }

        // Whatever a rule says, nobody gets what they may not open (BR-10-008).
        var allowed = (await users.ListAsync(e.OrganizationId, e.Transaction, cancellationToken))
            .Where(u => u.IsActive && u.Permissions.Contains(NotificationRules.ReadPermission) && u.Permissions.Contains(permission) && (e.BranchId is null || u.HasBranch(e.BranchId.Value))).ToList();
        var chosen = allowed.FindAll(u => route.IsPersonal ? u.Id == e.RecipientUserId : NotificationRules.IsRecipient(route, rule, u, permission));
        if (chosen.Count == 0 && rule is not null && !route.IsPersonal)
        {
            // Everybody whom the rule names has left or may no longer see it. Nobody wanted silence, so the default counts again.
            chosen = allowed.FindAll(u => NotificationRules.IsRecipient(route, null, u, permission));
        }

        // After the fallback: when the only recipient wrote the document, nobody else has to hear of it.
        var recipients = chosen.Where(u => e.ExceptUserIds?.Contains(u.Id) != true).Select(u => u.Id).ToArray();
        if (recipients.Length == 0)
        {
            LogNoRecipients(logger, e.Type, id);
            return;
        }

        // The rule also says how it is delivered; the job does the rest (US-10-15).
        var (digest, email) = (rule is { DeliveryMode: DeliveryModes.Digest } && !route.IsMandatory, rule is { ByEmail: true });
        await s.ExecuteAsync("INSERT INTO platform.notification_recipients (organization_id, notification_id, user_id, created_at, waits_for_digest, wants_email) SELECT @o, @id, u, @now, @digest, @email FROM unnest(@users) u",
            ("o", e.OrganizationId), ("id", id), ("now", now), ("users", recipients), ("digest", digest), ("email", email));
        if (!digest)
        {
            s.AfterCommit(() => push.Created(e.OrganizationId, id));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Notification {NotificationId} of type {NotificationType} has no recipients")]
    private static partial void LogNoRecipients(ILogger logger, string notificationType, Guid notificationId);
}
