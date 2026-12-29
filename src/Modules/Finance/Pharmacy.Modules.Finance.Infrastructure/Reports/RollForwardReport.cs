using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="Line"><c>Opening</c>, a type of movement, <c>Rounding</c> or <c>Closing</c>.</param>
/// <param name="Quantity">Base units; null for the rounding.</param>
public sealed record RollForwardRow(string Line, long? Quantity, decimal Value);

/// <summary>How the value of the stock changed in a period (US-09-09, FR-09-026, RC-04): opening value + movements = closing value.</summary>
public sealed class RollForwardReport(ReportRunner reports, IStockHistory stock) : IReport
{
    private static readonly ReportDefinition<RollForwardRow> Definition = new("stock-roll-forward", true,
    [
        new("line", "Line", "البند", r => r.Line),
        new("quantity", "Quantity (units)", "الكمية (وحدات)", r => r.Quantity),
        new("value", "Value", "القيمة", r => r.Value),
    ]);

    public static ReportInfo About { get; } = new("inventory/roll-forward", "reports.inventory.read");

    public ReportInfo Info => About;

    public Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct) => reports.LoadAsync(call, Definition, async (scope, token) =>
    {
        var (o, b) = (scope.OrganizationId, scope.BranchId);
        var opening = await stock.GetAsOfAsync(o, b, scope.Period.From.AddDays(-1), token);
        var closing = await stock.GetAsOfAsync(o, b, scope.Period.To, token);
        List<RollForwardRow> changes = [.. (await stock.GetDaysAsync(o, b, scope.Period.From, scope.Period.To, token)).GroupBy(d => d.Type).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new RollForwardRow(g.Key, g.Sum(d => d.Quantity), g.Sum(d => d.Value)))];
        var (openingValue, closingValue) = (opening.Sum(x => x.Value) + 0.00m, closing.Sum(x => x.Value) + 0.00m);

        // A batch is rounded as a whole and each of its movements on its own: three units of 0.3333 are 1.00, sold one by one 0.99.
        var rounding = closingValue - openingValue - changes.Sum(c => c.Value);
        List<RollForwardRow> rows =
        [
            new("Opening", opening.Sum(x => (long)x.OnHand), openingValue), .. changes,
            .. rounding == 0 ? Array.Empty<RollForwardRow>() : [new("Rounding", null, rounding)],
            new("Closing", closing.Sum(x => (long)x.OnHand), closingValue),
        ];
        return new ReportResult<RollForwardRow>(rows, new { openingValue, change = closingValue - openingValue, closingValue }, []);
    }, ct);
}
