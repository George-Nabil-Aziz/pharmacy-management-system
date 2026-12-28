using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.SupplierReturns;

/// <param name="Number">Part of the number.</param>
/// <param name="From">First posting date (business date). Drafts have none, so a date filter leaves them out.</param>
public sealed record SupplierReturnFilter(string? Status, Guid? SupplierId, string? ReasonCode, string? Number, Guid? MedicineId, DateOnly? From, DateOnly? To, int? Page, int? PageSize);

public sealed record SupplierReturnListItem(
    Guid Id, string Status, string? Number, ReceiptSupplier Supplier, string ReasonCode, decimal TotalValue, int LineCount, DateOnly? BusinessDate, DateTimeOffset? PostedAt, DateTimeOffset CreatedAt);

/// <param name="Expiring">Only what has expired or expires within the near-expiry threshold of the branch.</param>
/// <param name="ReturnId">The draft that is edited: what it holds counts as available.</param>
public sealed record EligibleBatchFilter(Guid? SupplierId, Guid? MedicineId, bool? Expiring, Guid? ReturnId);

/// <param name="State"><c>Quarantined</c>, <c>Expired</c> or <c>DoNotSellWindow</c>; null for a batch that may still be sold.</param>
/// <param name="Available">Base units.</param>
public sealed record EligibleBatch(Guid BatchId, SupplierReturnMedicine Medicine, string BatchNumber, DateOnly ExpiryDate, string? State, int Available, decimal UnitCost);

/// <summary>Reads returns to suppliers and the batches that can go back.</summary>
public sealed class SupplierReturnQueries(Db db, ICatalogQueries catalog, IInventoryLedger ledger, ISupplierReturnStock stock, ISettingsReader settings)
{
    private const string From = """
         FROM procurement.supplier_returns r JOIN procurement.suppliers s ON s.organization_id = r.organization_id AND s.id = r.supplier_id
         WHERE r.organization_id = @o AND r.branch_id = @b
           AND (@status::text IS NULL OR r.status = @status)
           AND (@supplier::uuid IS NULL OR r.supplier_id = @supplier)
           AND (@reason::text IS NULL OR r.reason_code = @reason)
           AND (@number::text IS NULL OR position(@number IN r.number) > 0)
           AND (@from::date IS NULL OR r.business_date >= @from)
           AND (@to::date IS NULL OR r.business_date <= @to)
           AND (@medicine::uuid IS NULL OR EXISTS (
               SELECT 1 FROM procurement.supplier_return_lines l WHERE l.organization_id = @o AND l.medicine_id = @medicine AND l.supplier_return_id = r.id))
        """;

    /// <summary>The returns of a branch: drafts first, then by posting date, newest first.</summary>
    public async Task<Result<Page<SupplierReturnListItem>>> ListAsync(Actor actor, Guid branchId, SupplierReturnFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var errors = new List<(string, string)>();
        if (filter.Status is not (null or "Draft" or "Posted")) errors.Add(("status", "COMMON.INVALID_ENUM"));
        if (filter.ReasonCode is not null && !SupplierReturnReason.All.Contains(filter.ReasonCode)) errors.Add(("reasonCode", "COMMON.INVALID_ENUM"));
        if (filter.From > filter.To) errors.Add(("from", "COMMON.OUT_OF_RANGE"));
        var paging = Paging.From(filter.Page, filter.PageSize);
        if ((errors.Count > 0 ? Errors.Validation([.. errors]) : paging.Error) is { } invalid)
        {
            return Result<Page<SupplierReturnListItem>>.Failure(invalid);
        }

        var number = BatchFormat.LatinDigits(filter.Number).Trim().ToUpperInvariant();
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("b", branchId), ("status", filter.Status), ("supplier", filter.SupplierId), ("reason", filter.ReasonCode), ("number", number.Length > 0 ? number : null),
            ("from", filter.From), ("to", filter.To), ("medicine", filter.MedicineId), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset),
        ];
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*)" + From, parameters);
        var items = await s.QueryAsync($"""
            SELECT r.*, {ReceiptSupplier.Columns}, (SELECT count(*)::integer FROM procurement.supplier_return_lines l WHERE l.supplier_return_id = r.id) AS line_count
            {From} ORDER BY r.business_date DESC NULLS FIRST, r.posted_at DESC, r.created_at DESC, r.id LIMIT @limit OFFSET @offset
            """, r => new SupplierReturnListItem(r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<string>("number"), ReceiptSupplier.Map(r), r.Get<string>("reason_code")!, r.Get<decimal>("total_value"),
                r.Get<int>("line_count"), r.Get<DateOnly?>("business_date"), r.Get<DateTimeOffset?>("posted_at"), r.Get<DateTimeOffset>("created_at")), parameters);
        return Result<Page<SupplierReturnListItem>>.Success(new Page<SupplierReturnListItem>(items, paging.Value.Number, paging.Value.Size, total));
    }

    public Task<Result<SupplierReturnView>> GetAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(ReceiptReader.OneSnapshot);
            return await ReadAsync(s, actor, branchId, id) is { } found ? Result<SupplierReturnView>.Success(found) : Result<SupplierReturnView>.Failure(SupplierReturnErrors.NotFound);
        }, ct);

    /// <summary>What the branch can give back to the supplier now, the first to expire first (FR-05-043).</summary>
    public async Task<Result<IReadOnlyList<EligibleBatch>>> EligibleAsync(Actor actor, Guid branchId, EligibleBatchFilter filter, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(filter);
        var expiring = filter.Expiring ?? false;
        if (filter.SupplierId is null || (filter.MedicineId is null && !expiring))
        {
            return Result<IReadOnlyList<EligibleBatch>>.Failure(Errors.Validation((filter.SupplierId is null ? "supplierId" : "medicineId", "COMMON.REQUIRED")));
        }

        var context = await ledger.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        var through = expiring ? context.BusinessDate.AddDays(await settings.GetAsync(PharmacySettings.NearExpiryThresholdDays, actor.OrganizationId, branchId, ct)) : (DateOnly?)null;
        var batches = await stock.FindAsync(context, filter.SupplierId.Value, filter.MedicineId, through, filter.ReturnId, ct);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. batches.Select(b => b.MedicineId).Distinct()], null, ct);
        return Result<IReadOnlyList<EligibleBatch>>.Success([.. batches.Select(b => new EligibleBatch(b.BatchId, SupplierReturnMedicine.Of(medicines[b.MedicineId]), b.BatchNumber, b.ExpiryDate, b.State, b.Available, b.UnitCost))]);
    }

    /// <summary>The return, or null. Works in a transaction, so that the other modules read on the same connection.</summary>
    internal async Task<SupplierReturnView?> ReadAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("id", id)];
        var found = await s.FirstAsync(SupplierReturnView.Select, SupplierReturnView.Map, parameters);
        if (found is null)
        {
            return null;
        }

        var ids = await s.QueryAsync("SELECT medicine_id, batch_id FROM procurement.supplier_return_lines WHERE organization_id = @o AND supplier_return_id = @id", r => (Medicine: r.GetGuid(0), Batch: r.GetGuid(1)), parameters);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, [.. ids.Select(i => i.Medicine).Distinct()], s.Transaction, s.Ct);
        var labels = await stock.GetLabelsAsync(s.Transaction!, actor.OrganizationId, [.. ids.Select(i => i.Batch)], s.Ct);
        return found with
        {
            Lines = await s.QueryAsync(SupplierReturnLineView.Select, r => SupplierReturnLineView.Map(r, medicines, labels), parameters),
            NeedsAnotherPerson = found.Status == "Draft" && medicines.Values.Any(m => m.IsControlled) && (found.CreatedBy == actor.UserId || found.EditedBy.Contains(actor.UserId)),
        };
    }

    /// <summary>Locks the return until the transaction ends, so that edits, discarding and posting of one return run one after the other, and returns it as it is then.</summary>
    internal async Task<SupplierReturnView?> LockAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        await s.ExecuteAsync("SELECT 1 FROM procurement.supplier_returns WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE", ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        return await ReadAsync(s, actor, branchId, id);
    }
}

/// <summary>Numbers of returns to suppliers for the stock card.</summary>
public sealed class SupplierReturnNumbers(Db db) : IStockDocumentNumbers
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> documentIds, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("SELECT id, number FROM procurement.supplier_returns WHERE organization_id = @o AND id = ANY(@ids) AND number IS NOT NULL", r => (Id: r.GetGuid(0), Number: r.GetString(1)),
            ("o", organizationId), ("ids", documentIds.ToArray()))).ToDictionary(d => d.Id, d => d.Number);
    }
}
