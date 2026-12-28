using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Finance.Infrastructure.Expenses;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>An expense or its reversal, or everything of a category or of the period (without <paramref name="Entry"/>).</summary>
/// <param name="Count">Expenses without the reversals.</param>
public sealed record ExpenseRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpenseEntry? Entry,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpenseCategoryRef? Category,
    int Count, decimal Amount)
{
    internal static ExpenseRow Sum(ExpenseCategoryRef? category, IReadOnlyCollection<ExpenseEntry> entries) => new(null, category, entries.Count(e => e.Kind == "Expense"), entries.Sum(e => e.Amount) + 0.00m);
}

/// <summary>What was spent, by document or by category (US-09-14, FR-09-035). A reversal is a line of its own on its own day.</summary>
public sealed class ExpensesReport(ReportRunner reports, ExpenseEntries expenses) : IReport
{
    private const string Entry = "expense";

    private static readonly Dictionary<string, ReportDefinition<ExpenseRow>> Definitions = new()
    {
        [Entry] = new("expenses", true,
        [
            new("businessDate", "Date", "التاريخ", r => r.Entry?.BusinessDate),
            new("kind", "Kind", "النوع", r => r.Entry?.Kind),
            new("categoryNameEn", "Category", "البند بالإنجليزية", r => r.Category?.NameEn),
            new("categoryNameAr", "Category in Arabic", "البند", r => r.Category?.NameAr),
            new("description", "Description", "الوصف", r => r.Entry?.Description),
            new("referenceNumber", "Reference", "رقم المرجع", r => r.Entry?.ReferenceNumber),
            new("paymentMethod", "Payment method", "طريقة الدفع", r => r.Entry?.PaymentMethod),
            new("paymentSource", "Paid from", "مصدر الدفع", r => r.Entry?.PaymentSource),
            new("status", "Status", "الحالة", r => r.Entry?.Status),
            new("byName", "By", "بواسطة", r => r.Entry?.ByName),
            new("amount", "Amount", "المبلغ", r => r.Amount),
        ]),
        [Group.Category] = new("expenses-by-category", true,
        [
            new("categoryNameEn", "Category", "البند بالإنجليزية", r => r.Category?.NameEn),
            new("categoryNameAr", "Category in Arabic", "البند", r => r.Category?.NameAr),
            new("count", "Expenses", "عدد المصروفات", r => r.Count),
            new("amount", "Amount", "المبلغ", r => r.Amount),
        ]),
    };

    public static ReportInfo About { get; } = new("expenses", "reports.finance.read");

    public ReportInfo Info => About;

    /// <summary><c>groupBy</c>: <c>expense</c> (default) or <c>category</c>. <c>categoryId</c>, <c>status</c>, <c>paymentMethod</c>: only these; the totals are then theirs.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var (groupBy, category) = (call.Choice("groupBy", Definitions.Keys, ReportErrors.InvalidGroupBy), call.Id("categoryId"));
        var status = call.Text("status") is null ? null : call.Choice("status", [ExpenseView.Approved, ExpenseView.Reversed]);
        var method = call.Text("paymentMethod") is null ? null : call.Choice("paymentMethod", ExpenseInput.Methods);
        return reports.LoadAsync(call, Definitions[groupBy], async (scope, token) =>
        {
            var entries = (await expenses.GetAsync(scope.OrganizationId, scope.BranchId, scope.Period.From, scope.Period.To, token))
                .Where(e => (category is null || e.Category.Id == category) && (status is null || e.Status == status) && (method is null || e.PaymentMethod == method)).ToList();
            List<ExpenseRow> byCategory = [.. entries.GroupBy(e => e.Category).Select(g => ExpenseRow.Sum(g.Key, [.. g])).OrderByDescending(r => r.Amount).ThenBy(r => r.Category!.NameAr, StringComparer.Ordinal)];
            var total = ExpenseRow.Sum(null, entries);
            var totals = new { total.Count, total.Amount, categories = byCategory };
            return new ReportResult<ExpenseRow>(groupBy == Entry ? [.. entries.Select(e => new ExpenseRow(e, e.Category, e.Kind == "Expense" ? 1 : 0, e.Amount))] : byCategory, totals,
                groupBy == Entry ? [.. byCategory.Select(c => new TotalLine<ExpenseRow>(c.Category!.NameEn, c.Category.NameAr, new ExpenseRow(null, null, c.Count, c.Amount))), new("Total", "الإجمالي", total)] : [new("Total", "الإجمالي", total)]);
        }, ct);
    }
}
