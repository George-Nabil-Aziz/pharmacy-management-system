using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.SupplierReturns;

/// <summary>
/// Returns to suppliers: a draft holds its stock (US-05-16), the posting takes it out and lowers what the pharmacy owes
/// (US-05-17). An inactive supplier still gets stock back (FR-05-006). Lock order: idempotency record, return and supplier, stock
/// (one call), ledger, document number.
/// </summary>
public sealed class SupplierReturnService(Db db, ICatalogQueries catalog, IInventoryLedger ledger, ISupplierReturnStock stock, IDocumentNumbers numbers, SupplierReturnQueries queries)
{
    private const string OverridePermission = "inventory.batches.override-fefo";

    /// <summary>At most once per key: a draft that is saved twice would hold the stock twice.</summary>
    public async Task<Result<SupplierReturnView>> CreateAsync(Actor actor, Guid branchId, SupplierReturnInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var draft = input.Validate();
        if (!draft.IsSuccess)
        {
            return Result<SupplierReturnView>.Failure(draft.Error!);
        }

        var context = await PrepareAsync(actor, branchId, ct);
        return await db.TransactOnceAsync(request, s => SaveAsync(s, actor, context, Guid.CreateVersion7(), draft.Value!, """
            INSERT INTO procurement.supplier_returns (id, organization_id, branch_id, supplier_id, status, reason_code, notes, total_value, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @o, @b, @supplier, 'Draft', @reason, @notes, @total, @at, @u, @at, @u)
            """), ct);
    }

    /// <summary>Replaces the header and all lines, and with them what the draft holds.</summary>
    public async Task<Result<SupplierReturnView>> UpdateAsync(Actor actor, Guid branchId, Guid id, SupplierReturnInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var draft = input.Validate();
        if (!draft.IsSuccess)
        {
            return Result<SupplierReturnView>.Failure(draft.Error!);
        }

        var context = await PrepareAsync(actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            var before = await queries.LockAsync(s, actor, branchId, id);
            if ((CheckDraft(before) ?? (before!.Etag != ifMatch ? Errors.Concurrency : null)) is { } refused)
            {
                return Result<SupplierReturnView>.Failure(refused);
            }

            return await SaveAsync(s, actor, context, id, draft.Value!, """
                UPDATE procurement.supplier_returns SET supplier_id = @supplier, reason_code = @reason, notes = @notes, total_value = @total, updated_at = @at, updated_by = @u,
                    edited_by = CASE WHEN @u = ANY(edited_by) THEN edited_by ELSE edited_by || @u END
                WHERE organization_id = @o AND branch_id = @b AND id = @id
                """);
        }, ct);
    }

    /// <summary>Discards a draft and gives its stock back.</summary>
    public async Task<Result> DeleteAsync(Actor actor, Guid branchId, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var context = await PrepareAsync(actor, branchId, ct);
        return await db.TransactAsync(async s =>
        {
            if (CheckDraft(await queries.LockAsync(s, actor, branchId, id)) is { } refused)
            {
                return Result.Failure(refused);
            }

            await stock.ReleaseAsync(s.Transaction!, context, id, s.Ct);
            await DeleteLinesAsync(s, actor, id);
            await s.ExecuteAsync("DELETE FROM procurement.supplier_returns WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", id));
            return Result.Success();
        }, ct);
    }

    /// <param name="ifMatch">Optional: refuses the posting when the draft was edited after the user saw it.</param>
    public async Task<Result<SupplierReturnView>> PostAsync(Actor actor, Guid branchId, Guid id, string? ifMatch, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var context = await PrepareAsync(actor, branchId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            var draft = await queries.LockAsync(s, actor, branchId, id);
            if ((CheckDraft(draft) ?? (ifMatch is not null && draft!.Etag != ifMatch ? Errors.Concurrency : draft!.NeedsAnotherPerson ? SupplierReturnErrors.SecondPersonRequired : null)) is { } refused)
            {
                return Result<SupplierReturnView>.Failure(refused);
            }

            if (await stock.IssueAsync(s.Transaction!, context, id, [.. draft!.Lines.Select(l => new BatchQuantity(l.BatchId, l.Quantity, l.Id))], s.Ct) is { } failure)
            {
                return Result<SupplierReturnView>.Failure(SupplierReturnErrors.Of(failure));
            }

            await SupplierLedger.LockAsync(s, actor.OrganizationId, branchId, draft.Supplier.Id);
            var number = await numbers.NextAsync(s.Transaction!, actor.OrganizationId, branchId, context.BranchCode, "SRT", context.BusinessDate.Year, s.Ct);
            await SupplierLedger.AppendAsync(s, actor, new LedgerEntry(branchId, draft.Supplier.Id, LedgerEntryType.DebitNote, draft.TotalValue, "SupplierReturn", id, number, context.BusinessDate, context.At));
            await s.ExecuteAsync("""
                UPDATE procurement.supplier_returns SET status = 'Posted', number = @number, business_date = @date, posted_at = @at, posted_by = @u, updated_at = @at, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("number", number), ("date", context.BusinessDate), ("at", context.At), ("u", actor.UserId), ("o", actor.OrganizationId), ("id", id));
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_RETURN_POSTED", "SupplierReturn", id, after: new
            {
                number, supplierId = draft.Supplier.Id, draft.ReasonCode, draft.TotalValue,
                lines = draft.Lines.Select(l => new { medicineId = l.Medicine.Id, l.BatchId, l.BatchNumber, l.Quantity, l.UnitCost, l.LineValue, l.SelectionMode }),
            }, branchId: branchId);
            return Result<SupplierReturnView>.Success((await queries.ReadAsync(s, actor, branchId, id))!);
        }, ct);
    }

    private Task<StockContext> PrepareAsync(Actor actor, Guid branchId, CancellationToken ct) => ledger.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);

    private static Error? CheckDraft(SupplierReturnView? found) => found is null ? SupplierReturnErrors.NotFound : found.Status != "Draft" ? SupplierReturnErrors.NotDraft : null;

    /// <summary>Holds the stock, then writes the header with <paramref name="headerSql"/> and one line for each batch.</summary>
    private async Task<Result<SupplierReturnView>> SaveAsync(DbSession s, Actor actor, StockContext context, Guid id, SupplierReturnDraft draft, string headerSql)
    {
        if (await SupplierService.LockActiveAsync(s, actor.OrganizationId, draft.SupplierId) is null)
        {
            return Result<SupplierReturnView>.Failure(SupplierService.NotFound);
        }

        var medicineIds = draft.Lines.Select(l => l.MedicineId).Distinct().ToList();
        if ((await catalog.GetMedicinesAsync(actor.OrganizationId, null, medicineIds, s.Transaction, s.Ct)).Count < medicineIds.Count)
        {
            return Result<SupplierReturnView>.Failure(SupplierReturnErrors.MedicineNotFound);
        }

        var reserved = await stock.ReserveAsync(s.Transaction!, context, id, draft.SupplierId, draft.Lines, actor.Can(OverridePermission), s.Ct);
        if (reserved.Failure is not null)
        {
            return Result<SupplierReturnView>.Failure(SupplierReturnErrors.Of(reserved, draft.Lines));
        }

        var values = reserved.Batches.Select(b => Money.Of(b.Quantity * b.UnitCost).RoundToDocument().Amount).ToArray();
        await DeleteLinesAsync(s, actor, id);
        await s.ExecuteAsync(headerSql, ("id", id), ("o", actor.OrganizationId), ("b", context.BranchId), ("supplier", draft.SupplierId), ("reason", draft.ReasonCode), ("notes", draft.Notes),
            ("total", values.Sum()), ("at", context.At), ("u", actor.UserId));
        await s.ExecuteAsync("""
            INSERT INTO procurement.supplier_return_lines (id, organization_id, supplier_return_id, line_no, medicine_id, batch_id, quantity, unit_cost, line_value, selection_mode)
            SELECT l.id, @o, @return, l.no, l.medicine, l.batch, l.quantity, l.cost, l.value, CASE WHEN l.manual THEN 'Manual' ELSE 'Fefo' END
            FROM unnest(@ids, @medicines, @batches, @quantities, @costs, @values, @manual) WITH ORDINALITY AS l (id, medicine, batch, quantity, cost, value, manual, no)
            """, ("o", actor.OrganizationId), ("return", id), ("ids", reserved.Batches.Select(_ => Guid.CreateVersion7()).ToArray()), ("medicines", reserved.Batches.Select(b => b.MedicineId).ToArray()),
            ("batches", reserved.Batches.Select(b => b.BatchId).ToArray()), ("quantities", reserved.Batches.Select(b => b.Quantity).ToArray()), ("costs", reserved.Batches.Select(b => b.UnitCost).ToArray()),
            ("values", values), ("manual", reserved.Batches.Select(b => b.IsManual).ToArray()));
        return Result<SupplierReturnView>.Success((await queries.ReadAsync(s, actor, context.BranchId, id))!);
    }

    private static Task<int> DeleteLinesAsync(DbSession s, Actor actor, Guid id)
        => s.ExecuteAsync("DELETE FROM procurement.supplier_return_lines WHERE organization_id = @o AND supplier_return_id = @id", ("o", actor.OrganizationId), ("id", id));
}
