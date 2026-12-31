using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Finance.Infrastructure.Expenses;

/// <param name="Kind"><c>Expense</c> on its own date with a positive amount, or <c>Reversal</c> on the date of the reversal with a negative one (BR-09-012).</param>
public sealed record ExpenseEntry(
    Guid ExpenseId, string Kind, DateOnly BusinessDate, ExpenseCategoryRef Category, string Description, string? ReferenceNumber, string PaymentMethod, string PaymentSource, string Status, string ByName, decimal Amount);

/// <summary>What the expenses of a branch are in every report: all of them read these entries, so they agree.</summary>
public sealed class ExpenseEntries(Db db)
{
    // (branch_id, expense_id, kind, business_date, amount); an expense that was reversed counts on its day, and against it on the other. One that waits
    // for approval or was rejected is in no report (BR-09-012).
    internal const string Entries = """
        SELECT organization_id, branch_id, id, 'Expense' AS kind, expense_date AS business_date, amount FROM finance.expenses WHERE status IN ('Approved', 'Reversed')
        UNION ALL SELECT organization_id, branch_id, id, 'Reversal', reversal_business_date, -amount FROM finance.expenses WHERE reversal_business_date IS NOT NULL
        """;

    /// <summary>The business dates whose expenses changed since this moment. An expense can be dated back, and counts from its approval.</summary>
    public async Task<IReadOnlyList<DateOnly>> GetChangedDatesAsync(Guid organizationId, Guid branchId, DateTimeOffset since, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync("""
            SELECT expense_date FROM finance.expenses WHERE organization_id = @o AND branch_id = @b AND recorded_at >= @since
            UNION SELECT expense_date FROM finance.expenses WHERE organization_id = @o AND branch_id = @b AND approved_at >= @since
            UNION SELECT reversal_business_date FROM finance.expenses WHERE organization_id = @o AND branch_id = @b AND reversed_at >= @since
            """, r => r.GetFieldValue<DateOnly>(0), ("o", organizationId), ("b", branchId), ("since", since.UtcDateTime));
    }

    public async Task<IReadOnlyList<ExpenseEntry>> GetAsync(Guid organizationId, Guid branchId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync($"""
            SELECT e.id, n.kind, n.business_date, c.id, c.name_en, c.name_ar, e.description, e.reference_number, e.payment_method, e.payment_source, e.status,
                CASE n.kind WHEN 'Expense' THEN e.recorded_by_name ELSE e.reversed_by_name END, n.amount
            FROM ({Entries}) n JOIN finance.expenses e ON e.organization_id = n.organization_id AND e.id = n.id
                JOIN finance.expense_categories c ON c.organization_id = e.organization_id AND c.id = e.expense_category_id
            WHERE n.organization_id = @o AND n.branch_id = @b AND n.business_date BETWEEN @from AND @to ORDER BY n.business_date, e.recorded_at, e.id, n.kind
            """, r => new ExpenseEntry(r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), new ExpenseCategoryRef(r.GetGuid(3), r.GetString(4), r.GetString(5)), r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
                r.GetString(8), r.GetString(9), r.GetString(10), r.GetString(11), r.GetDecimal(12)), ("o", organizationId), ("b", branchId), ("from", from), ("to", to));
    }
}
