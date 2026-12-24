using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <param name="Disposition"><c>Restocked</c> or <c>Discarded</c>.</param>
public sealed record DispositionInput(string? Disposition, string? Note);

internal sealed record InspectedLine(Guid Id, Guid AllocationId, Guid BatchId, int Quantity, string Disposition);

/// <summary>
/// Decides once for each returned item whether it goes back on the shelf or is lost (US-06-24). Lock order: idempotency record,
/// sale, [medicine and batch balance when it is restocked].
/// </summary>
public sealed class ReturnInspection(Db db, IInventoryLedger inventory)
{
    private sealed record Row(string ReturnStatus, Guid AllocationId, Guid BatchId, int Quantity, string Disposition);

    public async Task<Result<SalesReturnDetail>> SetAsync(Actor actor, Guid branchId, Guid returnId, Guid lineId, DispositionInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var note = Text.Clean(input.Note);
        var errors = new List<(string, string)>();
        if (input.Disposition is not (Dispositions.Restocked or Dispositions.Discarded)) errors.Add(("disposition", "COMMON.VALUE_INVALID"));
        if (note?.Length > 250) errors.Add(("note", "COMMON.TOO_LONG"));
        if (errors.Count > 0)
        {
            return Result<SalesReturnDetail>.Failure(Errors.Validation([.. errors]));
        }

        var context = await inventory.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        return await db.TransactOnceAsync(request, async s =>
        {
            (string, object?)[] key = [("o", actor.OrganizationId), ("id", returnId), ("line", lineId)];
            if (await SalesReturns.LockSaleAsync(s, actor, branchId, returnId) is null
                || await s.FirstAsync("""
                    SELECT t.status, n.sale_line_allocation_id, n.batch_id, n.quantity_base_units, n.disposition
                    FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id WHERE n.organization_id = @o AND n.sales_return_id = @id AND n.id = @line
                    """, r => new Row(r.GetString(0), r.GetGuid(1), r.GetGuid(2), r.GetInt32(3), r.GetString(4)), key) is not { } line)
            {
                return Result<SalesReturnDetail>.Failure(SalesErrors.ReturnNotFound);
            }

            var error = line.ReturnStatus != "Completed" ? SalesErrors.ReturnNotCompleted
                : line.Disposition != Dispositions.Pending ? SalesErrors.DispositionAlreadySet
                : await ApplyAsync(s, inventory, actor, context, returnId, [new InspectedLine(lineId, line.AllocationId, line.BatchId, line.Quantity, input.Disposition!)], note);
            return error is not null ? Result<SalesReturnDetail>.Failure(error)
                : Result<SalesReturnDetail>.Success((await ReturnReader.FindAsync(s, actor.OrganizationId, branchId, returnId, withCosts: false))!);
        }, ct);
    }

    /// <summary>
    /// Sets the dispositions of lines whose sale is locked, with one call of the stock ledger. The stock movement has the return
    /// and the line as its source. Null when it is done; after an error the caller rolls back.
    /// </summary>
    internal static async Task<Error?> ApplyAsync(DbSession s, IInventoryLedger inventory, Actor actor, StockContext context, Guid returnId, IReadOnlyList<InspectedLine> lines, string? note)
    {
        var restocked = lines.Where(l => l.Disposition == Dispositions.Restocked).ToList();
        if (restocked.Count > 0)
        {
            if (await inventory.ReturnAsync(s.Transaction!, context, StockReturn.SalesReturn, returnId, [.. restocked.Select(l => new BatchQuantity(l.BatchId, l.Quantity, l.Id))], s.Ct) is { } refused)
            {
                return refused.Code == "INVENTORY.BATCH_NOT_SELLABLE" ? SalesErrors.RestockNotAllowed(refused.Extensions) : refused.ToError();
            }

            await s.ExecuteAsync("""
                UPDATE sales.sale_line_allocations a SET restocked_quantity_base_units = a.restocked_quantity_base_units + n.quantity
                FROM unnest(@ids, @quantities) AS n (id, quantity) WHERE a.organization_id = @o AND a.id = n.id
                """, ("o", actor.OrganizationId), ("ids", restocked.Select(l => l.AllocationId).ToArray()), ("quantities", restocked.Select(l => l.Quantity).ToArray()));
        }

        await s.ExecuteAsync("""
            UPDATE sales.sales_return_lines l SET disposition = n.disposition, disposition_at = @at, disposition_business_date = @date, disposition_by = @u, disposition_note = @note
            FROM unnest(@ids, @dispositions) AS n (id, disposition) WHERE l.organization_id = @o AND l.sales_return_id = @return AND l.id = n.id
            """, ("o", actor.OrganizationId), ("return", returnId), ("at", context.At), ("date", context.BusinessDate), ("u", actor.UserId), ("note", note),
            ("ids", lines.Select(l => l.Id).ToArray()), ("dispositions", lines.Select(l => l.Disposition).ToArray()));
        foreach (var line in lines)
        {
            await s.AuditAsync(actor, "SALES.RETURN_DISPOSITION_SET", "SalesReturnLine", line.Id,
                after: new { salesReturnId = returnId, line.Disposition, line.BatchId, quantityBaseUnits = line.Quantity, note }, branchId: context.BranchId);
        }

        return null;
    }
}
