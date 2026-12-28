using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Finance.Infrastructure.Expenses;

public sealed record ExpenseCategoryRef(Guid Id, string NameEn, string NameAr);

/// <param name="BusinessDate">The day on which it lowers the expenses again.</param>
/// <param name="CashSessionId">The drawer that got the money back, only when a drawer had paid.</param>
public sealed record ExpenseReversal(DateTimeOffset At, DateOnly BusinessDate, string ByName, string Reason, Guid? CashSessionId);

public sealed record ExpenseAttachment(Guid Id, string ContentType, long SizeBytes, DateTimeOffset CreatedAt);

/// <param name="Status"><c>Approved</c> or <c>Reversed</c>.</param>
public sealed record ExpenseView(
    Guid Id, ExpenseCategoryRef Category, decimal Amount, DateOnly ExpenseDate, string PaymentMethod, string PaymentSource, Guid? CashSessionId, string Description, string? ReferenceNumber, string Status,
    DateTimeOffset RecordedAt, string RecordedByName, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpenseReversal? Reversal, IReadOnlyList<ExpenseAttachment> Attachments)
{
    public const string Approved = "Approved";
    public const string Reversed = "Reversed";

    internal const string From = " FROM finance.expenses e JOIN finance.expense_categories c ON c.organization_id = e.organization_id AND c.id = e.expense_category_id WHERE e.organization_id = @o AND e.branch_id = @b";
    internal const string Columns = "SELECT e.*, c.name_en, c.name_ar";

    internal static async Task<ExpenseView?> FindAsync(DbSession s, Guid organizationId, Guid branchId, Guid id)
    {
        (string, object?)[] key = [("o", organizationId), ("b", branchId), ("id", id)];
        var expense = await s.FirstAsync($"{Columns}{From} AND e.id = @id", Map, key);
        return expense is null ? null : expense with
        {
            Attachments = await s.QueryAsync("SELECT id, content_type, size_bytes, created_at FROM finance.expense_attachments WHERE organization_id = @o AND expense_id = @id ORDER BY created_at, id",
                r => new ExpenseAttachment(r.GetGuid(0), r.GetString(1), r.GetInt64(2), r.GetFieldValue<DateTimeOffset>(3)), key),
        };
    }

    /// <summary>Without the attachments.</summary>
    internal static ExpenseView Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), new ExpenseCategoryRef(r.Get<Guid>("expense_category_id"), r.Get<string>("name_en")!, r.Get<string>("name_ar")!), r.Get<decimal>("amount"),
        r.Get<DateOnly>("expense_date"), r.Get<string>("payment_method")!, r.Get<string>("payment_source")!, r.Get<Guid?>("cash_session_id"), r.Get<string>("description")!, r.Get<string>("reference_number"),
        r.Get<string>("status")!, r.Get<DateTimeOffset>("recorded_at"), r.Get<string>("recorded_by_name")!,
        r.Get<DateTimeOffset?>("reversed_at") is { } at ? new ExpenseReversal(at, r.Get<DateOnly>("reversal_business_date"), r.Get<string>("reversed_by_name")!, r.Get<string>("reversal_reason")!, r.Get<Guid?>("reversal_cash_session_id")) : null,
        []);
}
