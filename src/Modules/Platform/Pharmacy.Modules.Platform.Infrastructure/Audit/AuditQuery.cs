using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <summary>
/// The checked filter of an audit search as SQL. The page and the exported file use the same one, so a file contains exactly what the
/// search of the same user shows (US-10-05-AC4).
/// </summary>
internal sealed record AuditQuery(AuditFilter Filter, DateOnly From, DateOnly To, string[]? Codes)
{
    /// <summary>After <c>FROM platform.audit_logs</c>.</summary>
    public const string Where = """
         WHERE organization_id = @o
         AND occurred_at >= @from::timestamp AT TIME ZONE @zone AND occurred_at < @end::timestamp AT TIME ZONE @zone
         AND (@all OR branch_id = ANY(@branches))
         AND (@codes::text[] IS NULL OR action = ANY(@codes))
         AND (@actor::uuid IS NULL OR actor_user_id = @actor)
         AND (@actorType::text IS NULL OR actor_type = @actorType)
         AND (@branch::uuid IS NULL OR branch_id = @branch)
         AND (@entityType::text IS NULL OR entity_type = @entityType)
         AND (@entityId::uuid IS NULL OR entity_id = @entityId)
         AND (@correlation::text IS NULL OR correlation_id = @correlation)
        """;

    /// <summary>The rows of the filter, always of one organization.</summary>
    public const string Rows = "FROM platform.audit_logs" + Where;

    public static Result<AuditQuery> Of(Actor actor, AuditFilter filter)
    {
        if (filter.From is not { } from || filter.To is not { } to || from > to || to.DayNumber - from.DayNumber >= 366 || to == DateOnly.MaxValue)
        {
            return Fail(new Error("AUDIT.INVALID_DATE_RANGE", "Choose a start and an end date at most 366 days apart.", ErrorKind.Validation));
        }

        if (filter.ActorType is not (null or "User" or "System"))
        {
            return Fail(Errors.Validation(("actorType", "COMMON.VALUE_INVALID")));
        }

        var codes = (filter.EventCodes ?? []).SelectMany(c => (c ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        if (codes.Exists(c => !AuditEvents.All.ContainsKey(c)))
        {
            return Fail(new Error("AUDIT.UNKNOWN_EVENT_CODE", "The event code is not known.", ErrorKind.Validation));
        }

        if (filter.BranchId is { } branchId && AuditSearch.ScopeError(actor, branchId) is { } denied)
        {
            return Fail(denied);
        }

        // Category and outcome are properties of the event code, so the three filters become one list of codes.
        var wanted = codes.Count == 0 && filter.Category is null && filter.Outcome is null
            ? null
            : AuditEvents.All.Values.Where(e => (codes.Count == 0 || codes.Contains(e.Code)) && (filter.Category ?? e.Category) == e.Category && (filter.Outcome ?? e.Outcome) == e.Outcome).Select(e => e.Code).ToArray();
        return Result<AuditQuery>.Success(new AuditQuery(filter, from, to, wanted));
    }

    /// <summary>With the branches that the actor has now.</summary>
    public (string Name, object? Value)[] Parameters(Actor actor, params IEnumerable<(string Name, object? Value)> more) =>
    [
        ("o", actor.OrganizationId), ("from", From), ("end", To.AddDays(1)), ("zone", AuditSearch.ZoneOf(actor, Filter.BranchId)), ("all", actor.AllBranches), ("branches", actor.Branches.Select(b => b.Id).ToArray()),
        ("codes", Codes), ("actor", Filter.ActorUserId), ("actorType", Filter.ActorType), ("branch", Filter.BranchId), ("entityType", Filter.EntityType), ("entityId", Filter.EntityId), ("correlation", Filter.CorrelationId),
        .. more,
    ];

    private static Result<AuditQuery> Fail(Error error) => Result<AuditQuery>.Failure(error);
}
