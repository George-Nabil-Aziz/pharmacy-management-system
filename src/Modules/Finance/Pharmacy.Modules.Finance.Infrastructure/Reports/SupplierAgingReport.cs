using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Procurement.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

public sealed record SupplierRef(Guid Id, string Code, string? NameAr, string? NameEn);

/// <param name="Supplier">Null in the totals.</param>
/// <param name="Overdue">The four buckets after the due date together.</param>
/// <param name="Balance">Opening balance + buckets − unapplied credits; negative when the supplier owes the pharmacy.</param>
public sealed record AgingRow(
    SupplierRef? Supplier, decimal OpeningBalance, decimal NotDue, decimal Days1To30, decimal Days31To60, decimal Days61To90, decimal Over90, decimal UnappliedCredits, decimal Balance, decimal Overdue);

/// <summary>What the pharmacy owes each supplier on a date, by how long it is overdue (US-05-21, US-09-13).</summary>
public sealed class SupplierAgingReport(ReportRunner reports, ISupplierAging aging)
{
    private static readonly ReportDefinition<AgingRow> Definition = new("supplier-aging", false,
    [
        new("supplierCode", "Supplier code", "كود المورد", r => r.Supplier?.Code),
        new("supplierNameAr", "Supplier in Arabic", "المورد", r => r.Supplier?.NameAr),
        new("supplierNameEn", "Supplier", "المورد بالإنجليزية", r => r.Supplier?.NameEn),
        new("openingBalance", "Opening balance", "رصيد افتتاحي", r => r.OpeningBalance),
        new("notDue", "Not due", "لم يحل موعدها", r => r.NotDue),
        new("days1To30", "1-30 days late", "متأخر من 1 إلى 30 يومًا", r => r.Days1To30),
        new("days31To60", "31-60 days late", "متأخر من 31 إلى 60 يومًا", r => r.Days31To60),
        new("days61To90", "61-90 days late", "متأخر من 61 إلى 90 يومًا", r => r.Days61To90),
        new("over90", "More than 90 days late", "متأخر أكثر من 90 يومًا", r => r.Over90),
        new("unappliedCredits", "Unapplied credits", "أرصدة لنا لم تُستخدم", r => r.UnappliedCredits),
        new("balance", "Owed to the supplier", "المستحق للمورد", r => r.Balance),
        new("overdue", "Overdue", "إجمالي المتأخر", r => r.Overdue),
    ], OfOneDay: true);

    /// <summary>All branches together: the endpoint asks for <c>reports.organization.read</c>, and the user needs the scope of all branches, too (BR-02-015).</summary>
    /// <param name="permission">What the report needs for one branch.</param>
    public Task<IResult> RunForAllBranchesAsync(HttpContext http, string permission, ReportQuery query, CancellationToken ct)
    {
        var actor = http.Actor();
        return actor.AllBranches && actor.Can(permission) ? RunAsync(http, null, query, ct) : Task.FromResult(http.Problem(ReportErrors.AllBranchesDenied));
    }

    /// <param name="branchId">Null for all branches together.</param>
    public Task<IResult> RunAsync(HttpContext http, Guid? branchId, ReportQuery query, CancellationToken ct)
        => reports.RunAsync(http, branchId, query, Definition, [], async (scope, token) =>
        {
            List<AgingRow> rows = [.. (await aging.GetAsync(scope.OrganizationId, scope.Branch, scope.Period.To, token)).Select(r => new AgingRow(
                new SupplierRef(r.SupplierId, r.Code, r.NameAr, r.NameEn), r.OpeningBalance, r.NotDue, r.Days1To30, r.Days31To60, r.Days61To90, r.Over90, r.UnappliedCredits, r.Balance,
                r.Days1To30 + r.Days31To60 + r.Days61To90 + r.Over90))];
            return new ReportResult<AgingRow>(rows, new AgingRow(null, Sum(r => r.OpeningBalance), Sum(r => r.NotDue), Sum(r => r.Days1To30), Sum(r => r.Days31To60), Sum(r => r.Days61To90), Sum(r => r.Over90),
                Sum(r => r.UnappliedCredits), Sum(r => r.Balance), Sum(r => r.Overdue)));

            decimal Sum(Func<AgingRow, decimal> value) => rows.Sum(value) + 0.00m;
        }, ct);
}
