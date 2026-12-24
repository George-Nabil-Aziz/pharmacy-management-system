using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <param name="From">First posting date (business date). A period may have at most 366 days.</param>
public sealed record PurchaseHistoryFilter(Guid? MedicineId, Guid? SupplierId, DateOnly? From, DateOnly? To, int? Page, int? PageSize);

/// <summary>One posted receipt line. The effective unit cost is per base unit.</summary>
public sealed record PurchaseView(
    Guid ReceiptId, string ReceiptNumber, DateOnly BusinessDate, Guid BranchId, string BranchName, ReceiptSupplier Supplier, ReceiptMedicine Medicine, Guid BatchId, string BatchNumber, DateOnly ExpiryDate,
    int PackSize, int PaidPacks, int BonusPacks, decimal UnitCostPerPack, decimal DiscountPercent, decimal NetAmount, decimal EffectiveUnitCost);

/// <summary>What was bought, when, from whom and at what cost (US-05-08): lines of posted receipts, not of reversed ones, newest first.</summary>
public sealed class PurchaseHistory(Db db, ICatalogQueries catalog, IBranchDirectory branches)
{
    private const int MaxDays = 366;

    private static readonly Error Denied = new("IDENTITY.PERMISSION_DENIED", "Only users of all branches may see the purchases of all branches.", ErrorKind.Forbidden);

    private const string From = """
         FROM procurement.goods_receipt_lines l
         JOIN procurement.goods_receipts r ON r.organization_id = l.organization_id AND r.id = l.goods_receipt_id
         JOIN procurement.suppliers s ON s.organization_id = r.organization_id AND s.id = r.supplier_id
         WHERE l.organization_id = @o AND r.status = 'Posted'
           AND (@b::uuid IS NULL OR r.branch_id = @b)
           AND (@medicine::uuid IS NULL OR l.medicine_id = @medicine)
           AND (@supplier::uuid IS NULL OR r.supplier_id = @supplier)
           AND (@from::date IS NULL OR r.business_date >= @from)
           AND (@to::date IS NULL OR r.business_date <= @to)
        """;

    private const string Order = " ORDER BY r.posted_at DESC, r.id, l.line_no";

    /// <param name="branchId">Null for all branches, which needs organization-wide scope or <c>reports.organization.read</c>.</param>
    public async Task<Result<Page<PurchaseView>>> ListAsync(Actor actor, Guid? branchId, PurchaseHistoryFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        if (branchId is null && !actor.AllBranches && !actor.Can("reports.organization.read"))
        {
            return Result<Page<PurchaseView>>.Failure(Denied);
        }

        var paging = Paging.From(filter.Page, filter.PageSize);
        var badPeriod = filter.From > filter.To || filter.To?.DayNumber - filter.From?.DayNumber >= MaxDays;
        if ((badPeriod ? Errors.Validation(("from", "COMMON.OUT_OF_RANGE")) : paging.Error) is { } invalid)
        {
            return Result<Page<PurchaseView>>.Failure(invalid);
        }

        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("medicine", filter.MedicineId), ("supplier", filter.SupplierId), ("from", filter.From), ("to", filter.To),
            ("limit", paging.Value!.Size), ("offset", paging.Value.Offset),
        ];
        var branchNames = (await branches.ListAsync(actor.OrganizationId, ct)).ToDictionary(b => b.Id, b => b.Name);
        return await db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(ReceiptReader.OneSnapshot);
            var total = await s.ScalarAsync<long>("SELECT count(*)" + From, parameters);
            // Only the keys are sorted; the wide rows are read for the page alone.
            var page = await s.QueryAsync("SELECT l.id, l.medicine_id" + From + Order + " LIMIT @limit OFFSET @offset", r => (LineId: r.GetGuid(0), MedicineId: r.GetGuid(1)), parameters);
            var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. page.Select(l => l.MedicineId).Distinct()], s.Transaction, s.Ct);
            var items = await s.QueryAsync($"SELECT l.*, r.number, r.business_date, r.branch_id, {ReceiptSupplier.Columns}{From} AND l.id = ANY(@ids){Order}", r => new PurchaseView(
                r.Get<Guid>("goods_receipt_id"), r.Get<string>("number")!, r.Get<DateOnly>("business_date"), r.Get<Guid>("branch_id"), branchNames[r.Get<Guid>("branch_id")], ReceiptSupplier.Map(r),
                ReceiptMedicine.Of(medicines[r.Get<Guid>("medicine_id")]), r.Get<Guid>("batch_id"), r.Get<string>("batch_number")!, r.Get<DateOnly>("expiry_date"), r.Get<int>("pack_size"), r.Get<int>("paid_packs"),
                r.Get<int>("bonus_packs"), r.Get<decimal>("unit_cost_per_pack"), r.Get<decimal>("discount_percent"), r.Get<decimal>("net_amount"), r.Get<decimal>("effective_unit_cost")), [.. parameters, ("ids", page.Select(l => l.LineId).ToArray())]);
            return Result<Page<PurchaseView>>.Success(new Page<PurchaseView>(items, paging.Value.Number, paging.Value.Size, total));
        }, ct);
    }
}
