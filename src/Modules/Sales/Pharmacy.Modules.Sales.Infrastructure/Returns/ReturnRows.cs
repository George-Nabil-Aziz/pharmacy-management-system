using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

// The rows of a new return. The properties are the columns of the tables, in snake case.
internal sealed record ReturnRow(
    Guid Id, Guid OrganizationId, Guid BranchId, Guid SaleId, DateOnly BusinessDate, string Reason, bool OutOfWindow, string? OverrideReason, decimal RefundTotal, decimal TaxRefundTotal,
    DateTimeOffset CreatedAt, Guid CreatedBy, string CreatedByName, string Status = "PendingApproval");

internal sealed record ReturnLineRow(
    Guid Id, Guid OrganizationId, Guid SalesReturnId, int LineNumber, Guid SaleLineId, Guid SaleLineAllocationId, Guid BatchId, int QuantityBaseUnits, decimal RefundAmount, decimal TaxRefundAmount,
    decimal UnitCost, string Disposition = Dispositions.Pending);

internal sealed record RefundRow(
    Guid Id, Guid OrganizationId, Guid BranchId, Guid SalesReturnId, int Sequence, string Method, decimal Amount, string? TerminalReference, Guid CashSessionId, Guid? OverrideId, DateTimeOffset CreatedAt, Guid CreatedBy);

internal static class ReturnRows
{
    /// <summary>Stores a return that waits, and counts its quantities as returned.</summary>
    /// <returns>The lines that were inspected at the return, for its completion.</returns>
    public static async Task<IReadOnlyList<InspectedLine>> InsertAsync(DbSession s, Actor actor, StockContext context, ReturnRow row, ReturnPlan plan)
    {
        var lines = plan.Lines.Select((l, i) => new ReturnLineRow(
            Guid.CreateVersion7(), actor.OrganizationId, row.Id, i + 1, l.SaleLine.Id, l.Batch.AllocationId, l.Batch.BatchId, l.Quantity, l.Refund.Amount, l.Refund.Tax, l.Batch.UnitCost)).ToList();
        await SaleRows.InsertAsync(s, "sales.sales_returns", [row]);
        await SaleRows.InsertAsync(s, "sales.sales_return_lines", lines);
        await CountAsync(s, context.OrganizationId, row.Id, returned: true);
        return [.. lines.Zip(plan.Lines).Where(l => l.Second.Disposition != Dispositions.Pending)
            .Select(l => new InspectedLine(l.First.Id, l.First.SaleLineAllocationId, l.First.BatchId, l.First.QuantityBaseUnits, l.Second.Disposition))];
    }

    /// <summary>Adds the quantities of a return to the sale, or takes them out again when it is rejected. The database refuses more than was sold.</summary>
    public static async Task CountAsync(DbSession s, Guid organizationId, Guid returnId, bool returned)
    {
        (string, object?)[] parameters = [("o", organizationId), ("id", returnId), ("sign", returned ? 1 : -1)];
        await s.ExecuteAsync("""
            UPDATE sales.sale_line_allocations a SET returned_quantity_base_units = a.returned_quantity_base_units + @sign * n.quantity_base_units
            FROM sales.sales_return_lines n WHERE n.organization_id = @o AND n.sales_return_id = @id AND a.id = n.sale_line_allocation_id
            """, parameters);
        await s.ExecuteAsync("""
            UPDATE sales.sale_lines l SET returned_quantity_base_units = l.returned_quantity_base_units + @sign * n.quantity
            FROM (SELECT sale_line_id, sum(quantity_base_units)::integer AS quantity FROM sales.sales_return_lines WHERE organization_id = @o AND sales_return_id = @id GROUP BY sale_line_id) n
            WHERE l.organization_id = @o AND l.id = n.sale_line_id
            """, parameters);
    }
}
