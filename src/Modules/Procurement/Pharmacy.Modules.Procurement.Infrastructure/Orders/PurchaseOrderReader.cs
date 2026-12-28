using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Orders;

/// <summary>Reads one purchase order of a branch.</summary>
public sealed class PurchaseOrderReader(Db db, ICatalogQueries catalog)
{
    public Task<Result<PurchaseOrderView>> GetAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(ReceiptReader.OneSnapshot);
            return await ReadAsync(s, actor, branchId, id) is { } order ? Result<PurchaseOrderView>.Success(order) : Result<PurchaseOrderView>.Failure(PurchaseOrderErrors.NotFound);
        }, ct);

    public async Task<Result<ReceivableOrder>> GetReceivableAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
    {
        var order = await GetAsync(actor, branchId, id, ct);
        return order.Value is not { } o ? Result<ReceivableOrder>.Failure(order.Error!)
            : !OrderReceiving.IsOpen(o.Status) ? Result<ReceivableOrder>.Failure(PurchaseOrderErrors.NotReceivable)
            : Result<ReceivableOrder>.Success(new ReceivableOrder(o.Id, o.Number, o.Status, o.Supplier, o.Lines));
    }

    /// <summary>The order, or null. Works in a transaction, so that the catalog reads on the same connection.</summary>
    internal async Task<PurchaseOrderView?> ReadAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("id", id)];
        var order = await s.FirstAsync(PurchaseOrderView.Select, PurchaseOrderView.Map, parameters);
        if (order is null)
        {
            return null;
        }

        var medicineIds = await s.QueryAsync("SELECT medicine_id FROM procurement.purchase_order_lines WHERE organization_id = @o AND purchase_order_id = @id", r => r.GetGuid(0), parameters);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, medicineIds, s.Transaction, s.Ct);
        return order with { Lines = await s.QueryAsync(PurchaseOrderLineView.Select, r => PurchaseOrderLineView.Map(r, medicines), parameters) };
    }

    /// <summary>Locks the order until the transaction ends and returns it as it is then. Null when the branch has no such order.</summary>
    internal async Task<PurchaseOrderView?> LockAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        await s.ExecuteAsync("SELECT 1 FROM procurement.purchase_orders WHERE organization_id = @o AND branch_id = @b AND id = @id FOR UPDATE", ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        return await ReadAsync(s, actor, branchId, id);
    }
}
