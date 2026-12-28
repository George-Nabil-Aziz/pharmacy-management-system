using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <summary>
/// A cash session. <see cref="Closing"/> is left out while the session is open, so the expected cash cannot reach the
/// person who still has to count (FR-06-023).
/// </summary>
/// <param name="RefusedCounts">Counts that were refused because they differed too much and had no explanation (FR-06-024).</param>
public sealed record CashSessionView(
    Guid Id, Guid UserId, string UserName, string Status, DateTimeOffset OpenedAt, DateOnly OpeningBusinessDate, decimal OpeningFloat, int RefusedCounts,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CashSessionClosing? Closing)
{
    private const string Select = """
        SELECT id, user_id, user_name, status, opened_at, opening_business_date, opening_float, closing_type, closed_at, closed_by_user_id, closed_by_name,
               counted_cash, denomination_breakdown::text AS denominations, expected_cash, variance, variance_note, force_close_reason,
               (SELECT count(*)::integer FROM sales.refused_cash_counts r WHERE r.organization_id = cash_sessions.organization_id AND r.cash_session_id = cash_sessions.id) AS refused_counts
        FROM sales.cash_sessions
        """;

    internal static Task<List<CashSessionView>> QueryAsync(DbSession s, string suffix, params (string, object?)[] parameters) => s.QueryAsync($"{Select} {suffix}", Map, parameters);

    internal static Task<CashSessionView?> FindAsync(DbSession s, Guid organizationId, Guid branchId, Guid id)
        => s.FirstAsync(Select + " WHERE organization_id = @o AND branch_id = @b AND id = @id", Map, ("o", organizationId), ("b", branchId), ("id", id));

    private static CashSessionView Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<Guid>("user_id"), r.Get<string>("user_name")!, r.Get<string>("status")!,
        r.Get<DateTimeOffset>("opened_at"), r.Get<DateOnly>("opening_business_date"), r.Get<decimal>("opening_float"), r.Get<int>("refused_counts"),
        r.Get<string>("closing_type") is { } type
            ? new CashSessionClosing(type, r.Get<DateTimeOffset>("closed_at"), r.Get<Guid>("closed_by_user_id"), r.Get<string>("closed_by_name")!, r.Get<decimal>("counted_cash"),
                r.Get<string>("denominations") is { } json ? JsonSerializer.Deserialize<List<DenominationCount>>(json) : null,
                r.Get<decimal>("expected_cash"), r.Get<decimal>("variance"), r.Get<string>("variance_note"), r.Get<string>("force_close_reason"))
            : null);
}

/// <param name="Type"><c>Normal</c> (by the owner) or <c>Forced</c> (by a manager).</param>
/// <param name="Variance">Counted minus expected: negative when cash is missing.</param>
public sealed record CashSessionClosing(
    string Type, DateTimeOffset ClosedAt, Guid ClosedByUserId, string ClosedByName, decimal CountedCash, IReadOnlyList<DenominationCount>? Denominations,
    decimal ExpectedCash, decimal Variance, string? VarianceNote, string? ForceCloseReason);
