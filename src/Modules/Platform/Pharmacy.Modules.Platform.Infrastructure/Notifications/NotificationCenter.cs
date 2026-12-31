using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Platform.Infrastructure.Live;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

/// <summary>The notifications of the signed-in user (US-10-08). Every statement is limited to the user's own records (BR-10-025), and to what the user may still see (<see cref="NotificationAccess"/>).</summary>
public sealed class NotificationCenter(Db db, NotificationReader reader, NotificationPush push, TimeProvider clock)
{
    private static readonly string[] Statuses = ["Unread", "Read", "Dismissed"];

    /// <summary>Newest first; without a status, everything that is not dismissed.</summary>
    /// <param name="digest">Only what one digest contains. These notifications are not in the list otherwise.</param>
    /// <param name="since">The cursor of a notification: only what came after it, for a page that was not connected (FR-10-031).</param>
    public async Task<Result<CursorPage<NotificationItem>>> ListAsync(Actor actor, string? status, string? type, Guid? branchId, string? since, string? cursor, int? limit, Guid? digest, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var size = limit ?? 20;
        var errors = new List<(string, string)>();
        if (size is < 1 or > 100) errors.Add(("limit", "COMMON.LIMIT_INVALID"));
        if (status is not null && !Statuses.Contains(status)) errors.Add(("status", "COMMON.VALUE_INVALID"));
        var (after, newerThan) = (Cursor.From(cursor), Cursor.From(since, "since"));
        if (errors.Count > 0 || !after.IsSuccess || !newerThan.IsSuccess)
        {
            return Result<CursorPage<NotificationItem>>.Failure(errors.Count > 0 ? Errors.Validation([.. errors]) : after.Error ?? newerThan.Error!);
        }

        await using var s = await db.OpenAsync(cancellationToken);
        var rows = await s.QueryAsync($"""
            SELECT {NotificationItem.Columns}
            FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id
            WHERE r.organization_id = @o AND r.user_id = @u AND r.status = ANY(@status)
              AND CASE WHEN @digest::uuid IS NULL THEN {NotificationAccess.OnItsOwn} ELSE r.digest_id = @digest END
              AND {NotificationAccess.Visible} AND (@type::text IS NULL OR n.type = @type) AND (@branch::uuid IS NULL OR n.branch_id = @branch)
              AND (@at::timestamptz IS NULL OR (r.created_at, r.notification_id) < (@at, @id))
              AND (@sinceAt::timestamptz IS NULL OR (r.created_at, r.notification_id) > (@sinceAt, @sinceId))
            ORDER BY r.created_at DESC, r.notification_id DESC LIMIT @limit
            """, NotificationItem.Map, NotificationAccess.Of(actor).Parameters(("o", actor.OrganizationId), ("u", actor.UserId), ("status", status is null ? ["Unread", "Read"] : new[] { status }), ("type", type), ("branch", branchId), ("digest", digest),
            ("at", after.Value?.At), ("id", after.Value?.Id), ("sinceAt", newerThan.Value?.At), ("sinceId", newerThan.Value?.Id), ("limit", size + 1)));
        return Result<CursorPage<NotificationItem>>.Success(CursorPage<NotificationItem>.From(rows, size, i => new Cursor(i.CreatedAt, i.Id)));
    }

    public Task<UnreadCount> CountUnreadAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return reader.CountUnreadAsync(actor.OrganizationId, actor.UserId, NotificationAccess.Of(actor), cancellationToken);
    }

    /// <summary>Unread to Read. Repeating it changes nothing; a dismissed notification cannot become read again (BR-10-015).</summary>
    public Task<Result> MarkReadAsync(Actor actor, Guid id, CancellationToken cancellationToken)
        => ChangeAsync(actor, id, "SET status = 'Read', read_at = @now", "r.status = 'Unread'", cancellationToken);

    public Task<Result> DismissAsync(Actor actor, Guid id, CancellationToken cancellationToken)
        => ChangeAsync(actor, id, "SET status = 'Dismissed', dismissed_at = @now", "r.status <> 'Dismissed'", cancellationToken, dismissing: true);

    public async Task MarkAllReadAsync(Actor actor, Guid? branchId, string? type, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(cancellationToken);
        var changed = await s.ExecuteAsync($"""
            UPDATE platform.notification_recipients r SET status = 'Read', read_at = @now FROM platform.notifications n
            WHERE n.id = r.notification_id AND r.organization_id = @o AND r.user_id = @u AND r.status = 'Unread' AND {NotificationAccess.OnItsOwn} AND {NotificationAccess.Visible}
              AND (@branch::uuid IS NULL OR n.branch_id = @branch) AND (@type::text IS NULL OR n.type = @type)
            """, NotificationAccess.Of(actor).Parameters(("now", clock.GetUtcNow()), ("o", actor.OrganizationId), ("u", actor.UserId), ("branch", branchId), ("type", type)));
        if (changed > 0)
        {
            push.StatusChanged(actor.OrganizationId, actor.UserId, null, "Read"); // without a transaction, the statement above is committed
        }
    }

    private async Task<Result> ChangeAsync(Actor actor, Guid id, string change, string when, CancellationToken cancellationToken, bool dismissing = false)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(cancellationToken);
        const string own = "n.id = r.notification_id AND r.organization_id = @o AND r.user_id = @u AND r.notification_id = @id AND NOT r.waits_for_digest AND " + NotificationAccess.Visible;
        var parameters = NotificationAccess.Of(actor).Parameters(("now", clock.GetUtcNow()), ("o", actor.OrganizationId), ("u", actor.UserId), ("id", id));
        if (await s.ExecuteAsync($"UPDATE platform.notification_recipients r {change} FROM platform.notifications n WHERE {own} AND {when}", parameters) == 1)
        {
            push.StatusChanged(actor.OrganizationId, actor.UserId, id, dismissing ? "Dismissed" : "Read");
            return Result.Success();
        }

        return await s.ScalarAsync<string>($"SELECT r.status FROM platform.notification_recipients r, platform.notifications n WHERE {own}", parameters) switch
        {
            null => Result.Failure(new Error("NOTIFICATIONS.NOT_FOUND", "The notification was not found.", ErrorKind.NotFound)),
            "Dismissed" when !dismissing => Result.Failure(new Error("NOTIFICATIONS.INVALID_STATUS_TRANSITION", "A dismissed notification cannot be marked as read.", ErrorKind.Conflict)),
            _ => Result.Success(),
        };
    }
}
