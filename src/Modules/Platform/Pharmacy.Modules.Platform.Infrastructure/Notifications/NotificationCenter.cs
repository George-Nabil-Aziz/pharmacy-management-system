using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

public sealed record NotificationEntity(string Type, Guid Id);

/// <summary>The web app translates <paramref name="TitleKey"/> and <paramref name="BodyKey"/> with the parameters.</summary>
public sealed record NotificationItem(
    Guid Id, string Type, string Severity, Guid? BranchId, string TitleKey, string BodyKey, JsonElement Parameters, NotificationEntity? Entity, string Status, DateTimeOffset CreatedAt);

public sealed record UnreadCount(long Total, IReadOnlyDictionary<Guid, long> ByBranch);

/// <summary>The notifications of the signed-in user (US-10-08). Every statement is limited to the user's own records (BR-10-025).</summary>
public sealed class NotificationCenter(Db db, TimeProvider clock)
{
    private static readonly string[] Statuses = ["Unread", "Read", "Dismissed"];

    /// <summary>Newest first; without a status, everything that is not dismissed.</summary>
    public async Task<Result<CursorPage<NotificationItem>>> ListAsync(Actor actor, string? status, string? type, Guid? branchId, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var size = limit ?? 20;
        var errors = new List<(string, string)>();
        if (size is < 1 or > 100) errors.Add(("limit", "COMMON.LIMIT_INVALID"));
        if (status is not null && !Statuses.Contains(status)) errors.Add(("status", "COMMON.VALUE_INVALID"));
        var after = Cursor.From(cursor);
        if (errors.Count > 0 || !after.IsSuccess)
        {
            return Result<CursorPage<NotificationItem>>.Failure(errors.Count > 0 ? Errors.Validation([.. errors]) : after.Error!);
        }

        await using var s = await db.OpenAsync(cancellationToken);
        var rows = await s.QueryAsync("""
            SELECT n.id, n.type, n.branch_id, n.parameters::text, n.entity_type, n.entity_id, r.status, n.created_at
            FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id
            WHERE r.organization_id = @o AND r.user_id = @u AND r.status = ANY(@status)
              AND (@type::text IS NULL OR n.type = @type) AND (@branch::uuid IS NULL OR n.branch_id = @branch)
              AND (@at::timestamptz IS NULL OR (r.created_at, r.notification_id) < (@at, @id))
            ORDER BY r.created_at DESC, r.notification_id DESC LIMIT @limit
            """, Map, ("o", actor.OrganizationId), ("u", actor.UserId), ("status", status is null ? ["Unread", "Read"] : new[] { status }), ("type", type), ("branch", branchId),
            ("at", after.Value?.At), ("id", after.Value?.Id), ("limit", size + 1));
        return Result<CursorPage<NotificationItem>>.Success(CursorPage<NotificationItem>.From(rows, size, i => new Cursor(i.CreatedAt, i.Id)));
    }

    /// <summary>Notifications without a branch count in the total only.</summary>
    public async Task<UnreadCount> CountUnreadAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(cancellationToken);
        var rows = await s.QueryAsync("""
            SELECT n.branch_id, count(*) FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id
            WHERE r.organization_id = @o AND r.user_id = @u AND r.status = 'Unread' GROUP BY n.branch_id
            """, r => (Branch: r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), Count: r.GetInt64(1)), ("o", actor.OrganizationId), ("u", actor.UserId));
        return new UnreadCount(rows.Sum(r => r.Count), rows.Where(r => r.Branch is not null).ToDictionary(r => r.Branch!.Value, r => r.Count));
    }

    /// <summary>Unread to Read. Repeating it changes nothing; a dismissed notification cannot become read again (BR-10-015).</summary>
    public Task<Result> MarkReadAsync(Actor actor, Guid id, CancellationToken cancellationToken)
        => ChangeAsync(actor, id, "UPDATE platform.notification_recipients SET status = 'Read', read_at = @now WHERE organization_id = @o AND user_id = @u AND notification_id = @id AND status = 'Unread'", cancellationToken);

    public Task<Result> DismissAsync(Actor actor, Guid id, CancellationToken cancellationToken)
        => ChangeAsync(actor, id, "UPDATE platform.notification_recipients SET status = 'Dismissed', dismissed_at = @now WHERE organization_id = @o AND user_id = @u AND notification_id = @id AND status <> 'Dismissed'", cancellationToken, dismissing: true);

    public async Task MarkAllReadAsync(Actor actor, Guid? branchId, string? type, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(cancellationToken);
        await s.ExecuteAsync("""
            UPDATE platform.notification_recipients r SET status = 'Read', read_at = @now FROM platform.notifications n
            WHERE n.id = r.notification_id AND r.organization_id = @o AND r.user_id = @u AND r.status = 'Unread'
              AND (@branch::uuid IS NULL OR n.branch_id = @branch) AND (@type::text IS NULL OR n.type = @type)
            """, ("now", clock.GetUtcNow()), ("o", actor.OrganizationId), ("u", actor.UserId), ("branch", branchId), ("type", type));
    }

    private async Task<Result> ChangeAsync(Actor actor, Guid id, string update, CancellationToken cancellationToken, bool dismissing = false)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(cancellationToken);
        if (await s.ExecuteAsync(update, ("now", clock.GetUtcNow()), ("o", actor.OrganizationId), ("u", actor.UserId), ("id", id)) == 1)
        {
            return Result.Success();
        }

        return await s.ScalarAsync<string>("SELECT status FROM platform.notification_recipients WHERE organization_id = @o AND user_id = @u AND notification_id = @id",
            ("o", actor.OrganizationId), ("u", actor.UserId), ("id", id)) switch
        {
            null => Result.Failure(new Error("NOTIFICATIONS.NOT_FOUND", "The notification was not found.", ErrorKind.NotFound)),
            "Dismissed" when !dismissing => Result.Failure(new Error("NOTIFICATIONS.INVALID_STATUS_TRANSITION", "A dismissed notification cannot be marked as read.", ErrorKind.Conflict)),
            _ => Result.Success(),
        };
    }

    private static NotificationItem Map(Npgsql.NpgsqlDataReader r)
    {
        var route = NotificationRoutes.All[r.GetString(1)];
        return new NotificationItem(r.GetGuid(0), route.Type, route.Severity, r.IsDBNull(2) ? null : r.GetGuid(2), $"notifications:{route.Key}.title", $"notifications:{route.Key}.body",
            JsonSerializer.Deserialize<JsonElement>(r.GetString(3)), r.IsDBNull(4) || r.IsDBNull(5) ? null : new NotificationEntity(r.GetString(4), r.GetGuid(5)), r.GetString(6), r.GetFieldValue<DateTimeOffset>(7));
    }
}
