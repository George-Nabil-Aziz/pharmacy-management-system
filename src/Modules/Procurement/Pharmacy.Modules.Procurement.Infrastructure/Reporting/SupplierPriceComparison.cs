using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Reporting;

public sealed record SupplierPriceView(ReceiptSupplier Supplier, SupplierPrice Price);

public sealed record SupplierPriceList(ReceiptMedicine Medicine, DateOnly From, DateOnly To, IReadOnlyList<SupplierPriceView> Items);

/// <summary>What every supplier took for one medicine: posted receipts and posted invoices only (US-05-24).</summary>
public sealed class SupplierPriceComparison(Db db, ICatalogQueries catalog, IBranchDirectory branches, TimeProvider clock)
{
    private static readonly Error CostDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to see costs.", ErrorKind.Forbidden);

    public async Task<Result<SupplierPriceList>> CompareAsync(Actor actor, Guid medicineId, AnalysisFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        if (!actor.Can("catalog.costs.read"))
        {
            return Result<SupplierPriceList>.Failure(CostDenied);
        }

        var scope = await AnalysisScope.OfAsync(actor, filter, branches, clock, ct);
        if (!scope.IsSuccess)
        {
            return Result<SupplierPriceList>.Failure(scope.Error!);
        }

        if (!(await catalog.GetMedicinesAsync(actor.OrganizationId, null, [medicineId], null, ct)).TryGetValue(medicineId, out var medicine))
        {
            return Result<SupplierPriceList>.Failure(ReceiptErrors.MedicineNotFound);
        }

        await using var s = await db.OpenAsync(ct);
        var lines = await s.QueryAsync($"""
            SELECT l.*, r.posted_at, COALESCE(i.packs, 0)::integer AS invoiced, COALESCE(i.net, 0) AS invoiced_net, {ReceiptSupplier.Columns}
            FROM procurement.goods_receipt_lines l
            JOIN procurement.goods_receipts r ON r.organization_id = l.organization_id AND r.id = l.goods_receipt_id
            JOIN procurement.suppliers s ON s.organization_id = r.organization_id AND s.id = r.supplier_id
            LEFT JOIN LATERAL (
                SELECT sum(n.invoiced_packs) AS packs, sum(n.net_amount) AS net FROM procurement.supplier_invoice_lines n
                JOIN procurement.supplier_invoices v ON v.organization_id = n.organization_id AND v.id = n.supplier_invoice_id
                WHERE n.organization_id = @o AND n.goods_receipt_line_id = l.id AND v.status = 'Posted') i ON true
            WHERE l.organization_id = @o AND l.medicine_id = @medicine AND r.status = 'Posted' AND r.branch_id = ANY(@branches) AND r.business_date BETWEEN @from AND @to
            """, r => (Supplier: ReceiptSupplier.Map(r), Line: new PriceLine(r.Get<Guid>("supplier_id"), r.Get<Guid>("goods_receipt_id"), r.Get<DateTimeOffset>("posted_at"), r.Get<int>("paid_packs"),
                r.Get<int>("bonus_packs"), r.Get<int>("pack_size"), r.Get<decimal>("net_amount"), r.Get<int>("invoiced"), r.Get<decimal>("invoiced_net"))), [.. scope.Value!.Parameters, ("medicine", medicineId)]);
        var suppliers = lines.Select(l => l.Supplier).DistinctBy(l => l.Id).ToDictionary(l => l.Id);
        return Result<SupplierPriceList>.Success(new SupplierPriceList(ReceiptMedicine.Of(medicine), scope.Value.From, scope.Value.To,
            [.. SupplierPrice.Compare(lines.Select(l => l.Line)).Select(p => new SupplierPriceView(suppliers[p.SupplierId], p))]));
    }
}
