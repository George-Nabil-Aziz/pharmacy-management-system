using System.Text.Json.Serialization;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Sales.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="BusinessDate">The date on which it was closed.</param>
/// <param name="RefusedCounts">Counts before the closing that were refused because they differed too much and had no explanation (FR-06-024).</param>
public sealed record CashSessionRef(
    Guid Id, DateOnly BusinessDate, Guid CashierId, string CashierName, DateTimeOffset OpenedAt, DateTimeOffset ClosedAt, string ClosedByName, string ClosingType, string? VarianceNote,
    int RefusedCounts)
{
    internal static CashSessionRef Of(ClosedCashSession s) => new(s.Id, s.BusinessDate, s.CashierId, s.CashierName, s.OpenedAt, s.ClosedAt, s.ClosedByName, s.ClosingType, s.VarianceNote, s.RefusedCounts);
}

/// <summary>A closed cash session, or the sums of all of them (without <paramref name="Session"/>).</summary>
/// <param name="Shortages">The variance when cash is missing (negative), otherwise 0.</param>
/// <param name="Overages">The variance when there is too much cash, otherwise 0.</param>
public sealed record CashReconciliationRow(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CashSessionRef? Session, decimal ExpectedCash, decimal CountedCash, decimal Variance, decimal Shortages, decimal Overages);

/// <summary>Expected and counted cash of every closed session (US-09-07-AC5, FR-09-021).</summary>
public sealed class CashReconciliationReport(ReportRunner reports, ISalesReporting sales) : IReport
{
    private static readonly ReportDefinition<CashReconciliationRow> Definition = new("cash-reconciliation", true,
    [
        new("businessDate", "Closing date", "تاريخ الإغلاق", r => r.Session?.BusinessDate),
        new("cashierName", "Cashier", "الكاشير", r => r.Session?.CashierName),
        new("openedAt", "Opened at (UTC)", "وقت الفتح (UTC)", r => Utc(r.Session?.OpenedAt)),
        new("closedAt", "Closed at (UTC)", "وقت الإغلاق (UTC)", r => Utc(r.Session?.ClosedAt)),
        new("closedByName", "Closed by", "أغلقها", r => r.Session?.ClosedByName),
        new("closingType", "Type of closing", "نوع الإغلاق", r => r.Session?.ClosingType),
        new("expectedCash", "Expected cash", "النقدية المتوقعة", r => r.ExpectedCash),
        new("countedCash", "Counted cash", "النقدية الفعلية", r => r.CountedCash),
        new("variance", "Variance", "الفرق", r => r.Variance),
        new("shortages", "Shortage", "العجز", r => r.Shortages),
        new("overages", "Overage", "الزيادة", r => r.Overages),
        new("varianceNote", "Note", "ملاحظة", r => r.Session?.VarianceNote),
        new("refusedCounts", "Refused counts", "مرات العد المرفوضة", r => r.Session?.RefusedCounts),
        new("absVariance", "", "", r => Math.Abs(r.Variance), SortOnly: true),
    ]);

    public static ReportInfo About { get; } = new("cash-reconciliation", "reports.finance.read");

    public ReportInfo Info => About;

    /// <summary><c>nonZeroOnly</c>: only sessions with a difference, or with refused counts, which can hide one; the totals are then theirs.</summary>
    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var (cashierUserId, nonZeroOnly) = (call.Id("cashierUserId"), call.Flag("nonZeroOnly"));
        return reports.LoadAsync(call, Definition, async (scope, token) =>
        {
            var sessions = await sales.GetClosedCashSessionsAsync(scope.OrganizationId, scope.BranchId, scope.TimeZone, scope.Period.From, scope.Period.To, token);
            List<CashReconciliationRow> rows = [.. sessions.Where(s => (cashierUserId is null || s.CashierId == cashierUserId) && (!nonZeroOnly || s.Variance != 0 || s.RefusedCounts > 0))
                .Select(s => new CashReconciliationRow(CashSessionRef.Of(s), s.ExpectedCash, s.CountedCash, s.Variance, Math.Min(s.Variance, 0.00m), Math.Max(s.Variance, 0.00m)))];
            return new ReportResult<CashReconciliationRow>(rows, new CashReconciliationRow(null, rows.Sum(r => r.ExpectedCash) + 0.00m, rows.Sum(r => r.CountedCash) + 0.00m,
                rows.Sum(r => r.Variance) + 0.00m, rows.Sum(r => r.Shortages) + 0.00m, rows.Sum(r => r.Overages) + 0.00m));
        }, ct);
    }

    private static string? Utc(DateTimeOffset? time) => time?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
}
