using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <summary>Reads one supplier invoice of a branch.</summary>
public sealed class InvoiceReader(Db db, ICatalogQueries catalog)
{
    public Task<Result<InvoiceView>> GetAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            await s.ExecuteAsync(ReceiptReader.OneSnapshot);
            return await ReadAsync(s, actor, branchId, id) is { } invoice ? Result<InvoiceView>.Success(invoice) : Result<InvoiceView>.Failure(InvoiceErrors.NotFound);
        }, ct);

    /// <summary>The invoice, or null. Works in a transaction, so that the catalog reads on the same connection.</summary>
    internal async Task<InvoiceView?> ReadAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("b", branchId), ("id", id)];
        var invoice = await s.FirstAsync(InvoiceView.Select, InvoiceView.Map, parameters);
        if (invoice is null)
        {
            return null;
        }

        var medicineIds = await s.QueryAsync("SELECT DISTINCT medicine_id FROM procurement.supplier_invoice_lines WHERE organization_id = @o AND supplier_invoice_id = @id", r => r.GetGuid(0), parameters);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, null, medicineIds, s.Transaction, s.Ct);
        return invoice with { Lines = await s.QueryAsync(InvoiceLineView.Select, r => InvoiceLineView.Map(r, medicines), parameters) };
    }

    /// <summary>
    /// Locks the invoice until the transaction ends, so that changes, posting, payments and cancellation run one after the
    /// other, and returns it as it is then. The supplier keeps its status until then. Null when the branch has no such invoice.
    /// </summary>
    internal async Task<InvoiceView?> LockAsync(DbSession s, Actor actor, Guid branchId, Guid id)
    {
        await s.ExecuteAsync("""
            SELECT 1 FROM procurement.supplier_invoices v JOIN procurement.suppliers s ON s.organization_id = v.organization_id AND s.id = v.supplier_id
            WHERE v.organization_id = @o AND v.branch_id = @b AND v.id = @id FOR UPDATE OF v FOR SHARE OF s
            """, ("o", actor.OrganizationId), ("b", branchId), ("id", id));
        return await ReadAsync(s, actor, branchId, id);
    }
}
