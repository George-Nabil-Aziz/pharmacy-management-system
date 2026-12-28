using System.Text.Json;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <param name="From">First day, in the time zone of the branch.</param>
/// <param name="To">Last day (included).</param>
/// <param name="EventCodes">One or more codes, repeated or separated by commas.</param>
public sealed record AuditFilter(
    DateOnly? From, DateOnly? To, string[]? EventCodes, string? Category, string? Outcome, Guid? ActorUserId, Guid? BranchId,
    string? EntityType, Guid? EntityId, string? CorrelationId, string? ActorType, string? Cursor, int? Limit);

/// <param name="ActorType">User, or System for background jobs, which have no user.</param>
/// <param name="ActorActive">False when the user was deactivated since.</param>
public sealed record AuditItem(
    Guid Id, string EventCode, string? Category, string Outcome, Guid? BranchId, string ActorType, Guid? ActorUserId, string? ActorName, bool ActorActive,
    string EntityType, Guid EntityId, string CorrelationId, DateTimeOffset OccurredAt);

public sealed record AuditChange(JsonElement? Before, JsonElement? After);

/// <param name="Changes">The changed fields only.</param>
/// <param name="IpAddress">Where the request came from; null for jobs and for entries before this was recorded.</param>
/// <param name="SealStatus">Unsealed for some seconds, then Sealed, and Verified after the next good check of the chain (US-10-03).</param>
/// <param name="ChainSequence">Its number in the chain of the organization.</param>
public sealed record AuditDetail(AuditItem Entry, IReadOnlyDictionary<string, AuditChange> Changes, string? IpAddress, string? UserAgent, string SealStatus, long? ChainSequence, string? Hash);

internal sealed record AuditSeal(string Status, long? Sequence, string? Hash);

/// <summary>Search in the audit log (US-10-04). Users without organization-wide scope see only entries of their own branches (FR-10-013).</summary>
public sealed class AuditSearch(Db db, IUserDirectory users)
{
    private const string Select = "SELECT id, action, branch_id, actor_user_id, entity_type, entity_id, correlation_id, occurred_at, before_json::text, after_json::text, actor_type, host(ip_address), user_agent FROM platform.audit_logs WHERE organization_id = @o";

    private sealed record Row(Guid Id, string Action, Guid? BranchId, Guid? ActorUserId, string EntityType, Guid EntityId, string CorrelationId, DateTimeOffset OccurredAt, string? Before, string? After, string ActorType, string? IpAddress, string? UserAgent);

    public async Task<Result<CursorPage<AuditItem>>> SearchAsync(Actor actor, AuditFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.From is not { } from || filter.To is not { } to || from > to || to.DayNumber - from.DayNumber >= 366 || to == DateOnly.MaxValue)
        {
            return Fail(new Error("AUDIT.INVALID_DATE_RANGE", "Choose a start and an end date at most 366 days apart.", ErrorKind.Validation));
        }

        var limit = filter.Limit ?? 50;
        if (limit is < 1 or > 200)
        {
            return Fail(Errors.Validation(("limit", "COMMON.LIMIT_INVALID")));
        }

        if (filter.ActorType is not (null or "User" or "System"))
        {
            return Fail(Errors.Validation(("actorType", "COMMON.VALUE_INVALID")));
        }

        var cursor = Cursor.From(filter.Cursor);
        if (!cursor.IsSuccess)
        {
            return Fail(cursor.Error!);
        }

        var codes = (filter.EventCodes ?? []).SelectMany(c => c.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        if (codes.Exists(c => !AuditEvents.All.ContainsKey(c)))
        {
            return Fail(new Error("AUDIT.UNKNOWN_EVENT_CODE", "The event code is not known.", ErrorKind.Validation));
        }

        if (filter.BranchId is { } branchId && ScopeError(actor, branchId) is { } denied)
        {
            return Fail(denied);
        }

        // Category and outcome are properties of the event code, so the three filters become one list of codes.
        var wanted = codes.Count == 0 && filter.Category is null && filter.Outcome is null
            ? null
            : AuditEvents.All.Values.Where(e => (codes.Count == 0 || codes.Contains(e.Code)) && (filter.Category ?? e.Category) == e.Category && (filter.Outcome ?? e.Outcome) == e.Outcome).Select(e => e.Code).ToArray();
        var zone = ZoneOf(actor, filter.BranchId);

        await using var s = await db.OpenAsync(cancellationToken);
        var rows = await s.QueryAsync(Select + """
             AND occurred_at >= @from::timestamp AT TIME ZONE @zone AND occurred_at < @end::timestamp AT TIME ZONE @zone
             AND (@all OR branch_id = ANY(@branches))
             AND (@codes::text[] IS NULL OR action = ANY(@codes))
             AND (@actor::uuid IS NULL OR actor_user_id = @actor)
             AND (@actorType::text IS NULL OR actor_type = @actorType)
             AND (@branch::uuid IS NULL OR branch_id = @branch)
             AND (@entityType::text IS NULL OR entity_type = @entityType)
             AND (@entityId::uuid IS NULL OR entity_id = @entityId)
             AND (@correlation::text IS NULL OR correlation_id = @correlation)
             AND (@at::timestamptz IS NULL OR (occurred_at, id) < (@at, @id))
            ORDER BY occurred_at DESC, id DESC LIMIT @limit
            """, Map, ("o", actor.OrganizationId), ("from", from), ("end", to.AddDays(1)), ("zone", zone), ("all", actor.AllBranches), ("branches", actor.Branches.Select(b => b.Id).ToArray()),
            ("codes", wanted), ("actor", filter.ActorUserId), ("actorType", filter.ActorType), ("branch", filter.BranchId), ("entityType", filter.EntityType), ("entityId", filter.EntityId), ("correlation", filter.CorrelationId),
            ("at", cursor.Value?.At), ("id", cursor.Value?.Id), ("limit", limit + 1));
        var names = await NamesAsync(actor.OrganizationId, cancellationToken);
        return Result<CursorPage<AuditItem>>.Success(CursorPage<AuditItem>.From([.. rows.Select(r => Item(r, names))], limit, i => new Cursor(i.OccurredAt, i.Id)));
    }

    public async Task<Result<AuditDetail>> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(cancellationToken);
        var row = await s.FirstAsync(Select + " AND id = @id", Map, ("o", actor.OrganizationId), ("id", id));
        if (row is null)
        {
            return Result<AuditDetail>.Failure(new Error("COMMON.NOT_FOUND", "The audit entry was not found.", ErrorKind.NotFound));
        }

        if (!actor.AllBranches && (row.BranchId is null || !actor.HasBranch(row.BranchId.Value)))
        {
            return Result<AuditDetail>.Failure(AccessDenied);
        }

        var seal = (await s.FirstAsync("""
            SELECT chain_sequence, hash, chain_sequence <= (SELECT max(to_sequence) FROM platform.audit_chain_verifications WHERE organization_id = @o AND result = 'Passed') FROM platform.audit_logs WHERE organization_id = @o AND id = @id
            """, r => r.IsDBNull(0) ? new AuditSeal("Unsealed", null, null) : new AuditSeal(!r.IsDBNull(2) && r.GetBoolean(2) ? "Verified" : "Sealed", r.GetInt64(0), r.GetString(1)), ("o", actor.OrganizationId), ("id", id)))!;
        return Result<AuditDetail>.Success(new AuditDetail(Item(row, await NamesAsync(actor.OrganizationId, cancellationToken)), Diff(row.Before, row.After), row.IpAddress, row.UserAgent, seal.Status, seal.Sequence, seal.Hash));
    }

    /// <summary>The days of a filter are days of this branch, or of the user's own one.</summary>
    internal static string ZoneOf(Actor actor, Guid? branchId)
        => (actor.Branches.FirstOrDefault(b => b.Id == branchId) ?? actor.Branches.FirstOrDefault(b => b.IsDefault))?.TimeZone ?? "Africa/Cairo";

    internal static Error AccessDenied => new("IDENTITY.BRANCH_ACCESS_DENIED", "You do not have access to this branch.", ErrorKind.Forbidden);

    /// <summary>Why the actor cannot filter by this branch, or null.</summary>
    internal static Error? ScopeError(Actor actor, Guid branchId)
        => !actor.OrganizationBranchIds.Contains(branchId) ? new Error("ORG.BRANCH_NOT_FOUND", "The branch was not found.", ErrorKind.NotFound)
            : actor.HasBranch(branchId) ? null : AccessDenied;

    private static Result<CursorPage<AuditItem>> Fail(Error error) => Result<CursorPage<AuditItem>>.Failure(error);

    private async Task<Dictionary<Guid, UserInfo>> NamesAsync(Guid organizationId, CancellationToken cancellationToken)
        => (await users.ListAsync(organizationId, null, cancellationToken)).ToDictionary(u => u.Id);

    private static AuditItem Item(Row r, Dictionary<Guid, UserInfo> users)
    {
        var known = AuditEvents.All.GetValueOrDefault(r.Action);
        var user = r.ActorUserId is { } id ? users.GetValueOrDefault(id) : null;
        return new AuditItem(r.Id, r.Action, known?.Category, known?.Outcome ?? "Succeeded", r.BranchId, r.ActorType, r.ActorUserId, user?.FullName, user?.IsActive ?? false, r.EntityType, r.EntityId, r.CorrelationId, r.OccurredAt);
    }

    private static Dictionary<string, AuditChange> Diff(string? beforeJson, string? afterJson)
    {
        var (before, after) = (Fields(beforeJson), Fields(afterJson));
        return before.Keys.Union(after.Keys)
            .Select(k => (Key: k, Change: new AuditChange(before.TryGetValue(k, out var b) ? b : null, after.TryGetValue(k, out var a) ? a : null)))
            .Where(c => c.Change.Before is null || c.Change.After is null || !JsonElement.DeepEquals(c.Change.Before.Value, c.Change.After.Value))
            .ToDictionary(c => c.Key, c => c.Change);
    }

    private static Dictionary<string, JsonElement> Fields(string? json)
    {
        var value = json is null ? default : JsonSerializer.Deserialize<JsonElement>(json);
        return value.ValueKind switch
        {
            JsonValueKind.Undefined or JsonValueKind.Null => [],
            JsonValueKind.Object => value.EnumerateObject().ToDictionary(p => p.Name, p => p.Value),
            _ => new() { ["items"] = value }, // entries of barcodes before 2026-12-24 are lists, and an entry is never changed
        };
    }

    private static Row Map(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetString(4), r.GetGuid(5), r.GetString(6),
        r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9),
        r.GetString(10), r.IsDBNull(11) ? null : r.GetString(11), r.IsDBNull(12) ? null : r.GetString(12));
}
