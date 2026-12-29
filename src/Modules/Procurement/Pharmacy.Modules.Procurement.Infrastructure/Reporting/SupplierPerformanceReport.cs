using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Reporting;

/// <summary>Rates in percent with 1 decimal; null when there is nothing to measure.</summary>
/// <param name="DatedOrders">Orders with an expected date of which goods have come.</param>
/// <param name="OnTimeOrders">Those of them whose first goods came on that date or before.</param>
/// <param name="OrderedPacks">Of orders that should have come: goods were received, the order was closed or its date has passed.</param>
/// <param name="ReceivedPacks">For each line at most what was ordered.</param>
/// <param name="PriceVariancePercent">How much more the packs cost than their orders said.</param>
/// <param name="ReturnRatePercent">Value sent back, of the value received.</param>
public sealed record SupplierPerformanceView(
    ReceiptSupplier Supplier, int ReceiptCount, int DatedOrders, int OnTimeOrders, decimal? OnTimePercent, long OrderedPacks, long ReceivedPacks, decimal? FillRatePercent, decimal? PriceVariancePercent, decimal? ReturnRatePercent);

public sealed record SupplierPerformanceList(DateOnly From, DateOnly To, IReadOnlyList<SupplierPerformanceView> Items);

/// <summary>
/// How well suppliers deliver (US-05-23). Orders belong to the period in which they were approved, receipts and returns to the one in
/// which they were posted. Reversed receipts and cancelled orders do not count.
/// </summary>
public sealed class SupplierPerformanceReport(Db db, IBranchDirectory branches, TimeProvider clock)
{
    private static readonly string Query = $"""
        WITH zones AS (SELECT * FROM unnest(@branches, @zones) AS z (branch_id, zone)),
        orders AS (
            SELECT p.id, p.supplier_id, p.expected_delivery_date AS expected, p.status, z.zone,
                (SELECT min(r.supplier_delivery_date) FROM procurement.goods_receipts r WHERE r.organization_id = @o AND r.purchase_order_id = p.id AND r.status = 'Posted') AS came
            FROM procurement.purchase_orders p JOIN zones z ON z.branch_id = p.branch_id
            WHERE p.organization_id = @o AND (@supplier::uuid IS NULL OR p.supplier_id = @supplier) AND p.status IN ('Approved', 'PartiallyReceived', 'Received', 'Closed')
              AND (p.approved_at AT TIME ZONE z.zone)::date BETWEEN @from AND @to),
        times AS (
            SELECT supplier_id, count(*) FILTER (WHERE expected IS NOT NULL AND came IS NOT NULL) AS dated, count(*) FILTER (WHERE came <= expected) AS on_time FROM orders GROUP BY supplier_id),
        fills AS (
            SELECT o.supplier_id, sum(l.ordered_packs) AS ordered, sum(LEAST(l.received_paid_packs, l.ordered_packs)) AS received
            FROM orders o JOIN procurement.purchase_order_lines l ON l.organization_id = @o AND l.purchase_order_id = o.id
            WHERE o.came IS NOT NULL OR o.status = 'Closed' OR o.expected < (@now AT TIME ZONE o.zone)::date GROUP BY o.supplier_id),
        receipts AS (
            SELECT r.id, r.supplier_id, r.total_net_amount FROM procurement.goods_receipts r
            WHERE r.organization_id = @o AND r.branch_id = ANY(@branches) AND (@supplier::uuid IS NULL OR r.supplier_id = @supplier) AND r.status = 'Posted' AND r.business_date BETWEEN @from AND @to),
        received AS (SELECT supplier_id, count(*) AS receipts, sum(total_net_amount) AS value FROM receipts GROUP BY supplier_id),
        prices AS (
            SELECT r.supplier_id, sum((l.unit_cost_per_pack - p.expected_unit_cost_per_pack) * l.paid_packs) AS difference, sum(p.expected_unit_cost_per_pack * l.paid_packs) AS expected
            FROM receipts r JOIN procurement.goods_receipt_lines l ON l.organization_id = @o AND l.goods_receipt_id = r.id
            JOIN procurement.purchase_order_lines p ON p.organization_id = @o AND p.id = l.purchase_order_line_id GROUP BY r.supplier_id),
        returned AS (
            SELECT t.supplier_id, sum(t.total_value) AS value FROM procurement.supplier_returns t
            WHERE t.organization_id = @o AND t.branch_id = ANY(@branches) AND (@supplier::uuid IS NULL OR t.supplier_id = @supplier) AND t.status = 'Posted' AND t.business_date BETWEEN @from AND @to GROUP BY t.supplier_id)
        SELECT {ReceiptSupplier.Columns}, COALESCE(v.receipts, 0)::integer AS receipts, COALESCE(t.dated, 0)::integer AS dated, COALESCE(t.on_time, 0)::integer AS on_time, COALESCE(f.ordered, 0)::bigint AS ordered,
            COALESCE(f.received, 0)::bigint AS received, COALESCE(c.difference, 0) AS difference, COALESCE(c.expected, 0) AS expected, COALESCE(v.value, 0) AS value, COALESCE(b.value, 0) AS returned
        FROM procurement.suppliers s LEFT JOIN times t ON t.supplier_id = s.id LEFT JOIN fills f ON f.supplier_id = s.id LEFT JOIN received v ON v.supplier_id = s.id
            LEFT JOIN prices c ON c.supplier_id = s.id LEFT JOIN returned b ON b.supplier_id = s.id
        WHERE s.organization_id = @o AND (s.id = @supplier OR @supplier::uuid IS NULL AND num_nonnulls(t.supplier_id, v.supplier_id, b.supplier_id) > 0)
        ORDER BY COALESCE(s.name_ar, s.name_en), s.id
        """;

    /// <summary>The suppliers with orders, receipts or returns in the period.</summary>
    public Task<Result<SupplierPerformanceList>> ListAsync(Actor actor, AnalysisFilter filter, CancellationToken ct) => ReadAsync(actor, null, filter, ct);

    /// <summary>One supplier; without anything in the period its figures are 0 and its rates null.</summary>
    public async Task<Result<SupplierPerformanceList>> GetAsync(Actor actor, Guid supplierId, AnalysisFilter filter, CancellationToken ct)
    {
        var read = await ReadAsync(actor, supplierId, filter, ct);
        return read.IsSuccess && read.Value!.Items.Count == 0 ? Result<SupplierPerformanceList>.Failure(SupplierService.NotFound) : read;
    }

    private async Task<Result<SupplierPerformanceList>> ReadAsync(Actor actor, Guid? supplierId, AnalysisFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var scope = await AnalysisScope.OfAsync(actor, filter, branches, clock, ct);
        if (!scope.IsSuccess)
        {
            return Result<SupplierPerformanceList>.Failure(scope.Error!);
        }

        await using var s = await db.OpenAsync(ct);
        var items = await s.QueryAsync(Query, Map, [.. scope.Value!.Parameters, ("supplier", supplierId), ("now", clock.GetUtcNow())]);
        return Result<SupplierPerformanceList>.Success(new SupplierPerformanceList(scope.Value.From, scope.Value.To, items));
    }

    private static SupplierPerformanceView Map(NpgsqlDataReader r)
    {
        var (dated, onTime, ordered, received) = (r.Get<int>("dated"), r.Get<int>("on_time"), r.Get<long>("ordered"), r.Get<long>("received"));
        return new SupplierPerformanceView(ReceiptSupplier.Map(r), r.Get<int>("receipts"), dated, onTime, SupplierPerformance.Percent(onTime, dated), ordered, received, SupplierPerformance.Percent(received, ordered),
            SupplierPerformance.Percent(r.Get<decimal>("difference"), r.Get<decimal>("expected")), SupplierPerformance.Percent(r.Get<decimal>("returned"), r.Get<decimal>("value")));
    }
}
