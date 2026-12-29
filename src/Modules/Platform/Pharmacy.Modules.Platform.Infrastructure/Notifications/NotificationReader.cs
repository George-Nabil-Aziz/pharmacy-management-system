using System.Text.Json;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

public sealed record NotificationEntity(string Type, Guid Id);

/// <summary>The web app translates <paramref name="TitleKey"/> and <paramref name="BodyKey"/> with the parameters.</summary>
/// <param name="Cursor">Position in the list, for <c>since</c>.</param>
public sealed record NotificationItem(
    Guid Id, string Type, string Severity, Guid? BranchId, string TitleKey, string BodyKey, JsonElement Parameters, NotificationEntity? Entity, string Status, DateTimeOffset CreatedAt, string Cursor)
{
    /// <summary>For a query in which <c>n</c> is the notification and <c>r</c> the recipient.</summary>
    internal const string Columns = "n.id, n.type, n.branch_id, n.parameters::text, n.entity_type, n.entity_id, r.status, n.created_at";

    internal static NotificationItem Map(NpgsqlDataReader r)
    {
        var (route, id, createdAt) = (NotificationRoutes.All[r.GetString(1)], r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(7));
        return new NotificationItem(id, route.Type, route.Severity, r.IsDBNull(2) ? null : r.GetGuid(2), $"notifications:{route.Key}.title", $"notifications:{route.Key}.body",
            JsonSerializer.Deserialize<JsonElement>(r.GetString(3)), r.IsDBNull(4) || r.IsDBNull(5) ? null : new NotificationEntity(r.GetString(4), r.GetGuid(5)), r.GetString(6), createdAt, new Cursor(createdAt, id).ToString());
    }
}

public sealed record UnreadCount(long Total, IReadOnlyDictionary<Guid, long> ByBranch);

/// <summary>What the list of a user and the messages to their open pages have in common.</summary>
public sealed class NotificationReader(Db db, IUserDirectory users)
{
    /// <summary>The notification as each of its recipients sees it.</summary>
    public async Task<IReadOnlyList<(Guid UserId, NotificationItem Item)>> OfNotificationAsync(Guid organizationId, Guid notificationId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync($"""
            SELECT {NotificationItem.Columns}, r.user_id FROM platform.notifications n JOIN platform.notification_recipients r ON r.notification_id = n.id
            WHERE n.organization_id = @o AND n.id = @id AND r.status = 'Unread' AND {NotificationAccess.OnItsOwn}
            """, r => (r.GetGuid(8), NotificationItem.Map(r)), ("o", organizationId), ("id", notificationId));
    }

    /// <summary>For a message to an open page, which has no request with the rights of the user.</summary>
    public async Task<UnreadCount> CountUnreadAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken)
        => (await users.ListAsync(organizationId, null, cancellationToken)).FirstOrDefault(u => u.Id == userId) is { } user
            ? await CountUnreadAsync(organizationId, userId, NotificationAccess.Of(user), cancellationToken)
            : new UnreadCount(0, new Dictionary<Guid, long>());

    /// <summary>Notifications without a branch count in the total only.</summary>
    internal async Task<UnreadCount> CountUnreadAsync(Guid organizationId, Guid userId, NotificationAccess access, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        var rows = await s.QueryAsync($"""
            SELECT n.branch_id, count(*) FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id
            WHERE r.organization_id = @o AND r.user_id = @u AND r.status = 'Unread' AND {NotificationAccess.OnItsOwn} AND {NotificationAccess.Visible} GROUP BY n.branch_id
            """, r => (Branch: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Count: r.GetInt64(1)), access.Parameters(("o", organizationId), ("u", userId)));
        return new UnreadCount(rows.Sum(r => r.Count), rows.Where(r => r.Branch is not null).ToDictionary(r => r.Branch!.Value, r => r.Count));
    }
}
