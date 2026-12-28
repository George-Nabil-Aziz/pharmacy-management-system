using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <param name="From">First day, in the time zone of the branch.</param>
/// <param name="To">Last day (included).</param>
/// <param name="StatusClass">2 for accepted, 4 for refused, 5 for failed requests.</param>
/// <param name="Route">A route template, exactly as in the answer.</param>
public sealed record ActivityFilter(DateOnly? From, DateOnly? To, Guid? UserId, Guid? BranchId, int? StatusClass, string? Method, string? Route, string? Cursor, int? Limit);

public sealed record ActivityItem(
    Guid Id, DateTimeOffset OccurredAt, Guid? BranchId, Guid UserId, string? UserName, string Method, string Route, int StatusCode, int DurationMs, string CorrelationId, string? IpAddress, string? UserAgent);

/// <summary>Reads the action log (US-10-06), with the same scope as the audit log: without organization-wide scope only entries of the own branches (FR-10-013).</summary>
public sealed class ActivitySearch(Db db, IUserDirectory users)
{
    private const int MaxDays = 31;
    private static readonly string[] Methods = ["POST", "PUT", "PATCH", "DELETE"];

    public async Task<Result<CursorPage<ActivityItem>>> SearchAsync(Actor actor, ActivityFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.From is not { } from || filter.To is not { } to || from > to || to.DayNumber - from.DayNumber >= MaxDays || to == DateOnly.MaxValue)
        {
            return Fail(new Error("AUDIT.INVALID_DATE_RANGE", "Choose a start and an end date at most 31 days apart.", ErrorKind.Validation));
        }

        var limit = filter.Limit ?? 50;
        var errors = new List<(string, string)>();
        if (limit is < 1 or > 200) errors.Add(("limit", "COMMON.LIMIT_INVALID"));
        if (filter.StatusClass is not (null or 2 or 4 or 5)) errors.Add(("statusClass", "COMMON.VALUE_INVALID"));
        if (filter.Method is not null && !Methods.Contains(filter.Method)) errors.Add(("method", "COMMON.VALUE_INVALID"));
        if (errors.Count > 0)
        {
            return Fail(Errors.Validation([.. errors]));
        }

        var cursor = Cursor.From(filter.Cursor);
        if (!cursor.IsSuccess)
        {
            return Fail(cursor.Error!);
        }

        if (filter.BranchId is { } branchId && AuditSearch.ScopeError(actor, branchId) is { } denied)
        {
            return Fail(denied);
        }

        await using var s = await db.OpenAsync(cancellationToken);
        var rows = await s.QueryAsync("""
            SELECT id, occurred_at, branch_id, user_id, method, route_template, status_code, duration_ms, correlation_id, host(ip_address) AS ip, user_agent FROM platform.api_action_logs
            WHERE organization_id = @o
             AND occurred_at >= @from::timestamp AT TIME ZONE @zone AND occurred_at < @end::timestamp AT TIME ZONE @zone
             AND (@all OR branch_id = ANY(@branches))
             AND (@user::uuid IS NULL OR user_id = @user)
             AND (@branch::uuid IS NULL OR branch_id = @branch)
             AND (@class::int IS NULL OR status_code / 100 = @class)
             AND (@method::text IS NULL OR method = @method)
             AND (@route::text IS NULL OR route_template = @route)
             AND (@at::timestamptz IS NULL OR (occurred_at, id) < (@at, @id))
            ORDER BY occurred_at DESC, id DESC LIMIT @limit
            """, r => new ActivityItem(r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.Get<Guid?>("branch_id"), r.GetGuid(3), null, r.GetString(4), r.GetString(5), r.GetInt16(6), r.GetInt32(7), r.GetString(8), r.Get<string>("ip"), r.Get<string>("user_agent")),
            ("o", actor.OrganizationId), ("from", from), ("end", to.AddDays(1)), ("zone", AuditSearch.ZoneOf(actor, filter.BranchId)), ("all", actor.AllBranches), ("branches", actor.Branches.Select(b => b.Id).ToArray()),
            ("user", filter.UserId), ("branch", filter.BranchId), ("class", filter.StatusClass), ("method", filter.Method), ("route", filter.Route), ("at", cursor.Value?.At), ("id", cursor.Value?.Id), ("limit", limit + 1));
        var names = (await users.ListAsync(actor.OrganizationId, null, cancellationToken)).ToDictionary(u => u.Id, u => u.FullName);
        return Result<CursorPage<ActivityItem>>.Success(CursorPage<ActivityItem>.From([.. rows.Select(r => r with { UserName = names.GetValueOrDefault(r.UserId) })], limit, i => new Cursor(i.OccurredAt, i.Id)));
    }

    private static Result<CursorPage<ActivityItem>> Fail(Error error) => Result<CursorPage<ActivityItem>>.Failure(error);
}
