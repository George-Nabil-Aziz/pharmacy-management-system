using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

// The rows of a new sale. The properties are the columns of the tables, in snake case.
internal sealed record SaleRow(
    Guid Id, Guid OrganizationId, Guid BranchId, DateOnly BusinessDate, DateTimeOffset CompletedAt, Guid CashierUserId, string CashierName, Guid CashSessionId, bool PricesIncludeTax,
    decimal GrossAmount, decimal LineDiscountTotal, decimal InvoiceDiscountAmount, decimal NetAmount, decimal TaxAmount, decimal TotalAmount, decimal DiscountPercent,
    Guid? DiscountOverrideId, string? DiscountReason, SellerProfile Seller, Guid? PatientId, string? PatientName, string InvoiceNumber = "", string Status = "Completed");

internal sealed record SaleLineRow(
    Guid Id, Guid OrganizationId, Guid BranchId, Guid SaleId, int LineNumber, int CartLine, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, bool IsRxOnly, bool IsControlled,
    string Unit, int PackSize, string BaseUnitNameEn, string? BaseUnitNameAr, int Quantity, int QuantityBaseUnits, decimal UnitPrice, decimal GrossAmount, decimal LineDiscountAmount,
    decimal InvoiceDiscountShare, decimal DiscountAmountExTax, decimal NetAmount, string TaxCategoryCode, decimal TaxRatePercent, decimal TaxAmount, decimal TotalAmount,
    Guid? PrescriptionItemId, string? PrescriptionNumber, int? PrescriptionRemainingBaseUnits, string? BatchReason, int ReturnedQuantityBaseUnits = 0);

internal sealed record AllocationRow(
    Guid Id, Guid OrganizationId, Guid SaleLineId, Guid BatchId, string BatchNumber, DateOnly ExpiryDate, int QuantityBaseUnits, decimal UnitCost, bool IsFefoOverride,
    int ReturnedQuantityBaseUnits = 0, int RestockedQuantityBaseUnits = 0);

internal sealed record PaymentRow(
    Guid Id, Guid OrganizationId, Guid SaleId, int Sequence, string Method, decimal Amount, decimal? TenderedAmount, decimal? ChangeAmount, string? TerminalReference, string? CardLast4,
    DateTimeOffset CreatedAt, Guid CreatedBy);

internal sealed record SaleRows(SaleRow Sale, IReadOnlyList<SaleLineRow> Lines, IReadOnlyList<AllocationRow> Allocations, IReadOnlyList<PaymentRow> Payments)
{
    internal static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static SaleRows Create(
        Guid saleId, Actor actor, StockContext context, Guid cashSessionId, SellerProfile seller, PricedSale priced, IReadOnlyList<SettledPayment> payments, DiscountApproval? approval, string? discountReason,
        SalePatient? patient, DispensingPlan? dispensing)
    {
        var (a, organizationId) = (priced.Amounts, context.OrganizationId);
        var sale = new SaleRow(
            saleId, organizationId, context.BranchId, context.BusinessDate, context.At, actor.UserId, actor.FullName, cashSessionId, a.PricesIncludeTax,
            a.Gross, a.LineDiscounts, a.InvoiceDiscount, a.Net, a.Tax, a.Total, a.DiscountPercent, approval?.OverrideId, approval?.Reason ?? discountReason, seller,
            patient?.Id, patient?.FullName);
        SaleLineRow[] lines = [.. priced.Lines.Zip(a.Lines).Select((l, i) =>
        {
            var ((line, amounts), medicine) = (l, l.First.Item.Medicine);
            var item = line.Item.PrescriptionItemId is { } id ? dispensing!.Items[id] : null;
            return new SaleLineRow(
                Guid.CreateVersion7(), organizationId, context.BranchId, saleId, i + 1, line.CartLine, medicine.Id, medicine.TradeNameEn, medicine.TradeNameAr, medicine.RequiresPrescription, medicine.IsControlled,
                line.Unit, medicine.PackSize, medicine.BaseUnitNameEn, medicine.BaseUnitNameAr, amounts.Quantity, line.Part.QuantityBaseUnits, amounts.UnitPrice, amounts.Gross, amounts.LineDiscount,
                amounts.InvoiceDiscountShare, amounts.DiscountExTax, amounts.Net, medicine.TaxCategoryCode, amounts.TaxRatePercent, amounts.Tax, amounts.Total,
                item?.PrescriptionItemId, item?.PrescriptionNumber, item?.RemainingAfter, line.Item.BatchReason);
        })];
        return new SaleRows(sale, lines,
            [.. priced.Lines.Zip(lines).SelectMany(l => l.First.Batches.Select(b => new AllocationRow(
                Guid.CreateVersion7(), organizationId, l.Second.Id, b.BatchId, b.BatchNumber, b.ExpiryDate, b.Quantity, b.UnitCost, b.IsFefoOverride)))],
            [.. payments.Select((p, i) => new PaymentRow(
                Guid.CreateVersion7(), organizationId, saleId, i + 1, p.Method, p.Amount, p.TenderedAmount, p.ChangeAmount, p.TerminalReference, p.CardLast4, context.At, actor.UserId))]);
    }

    public async Task InsertAsync(DbSession s, string invoiceNumber)
    {
        await InsertAsync(s, "sales.sales", [Sale with { InvoiceNumber = invoiceNumber }]);
        await InsertAsync(s, "sales.sale_lines", Lines);
        await InsertAsync(s, "sales.sale_line_allocations", Allocations);
        await InsertAsync(s, "sales.payments", Payments);
    }

    /// <summary>One statement for all rows of a table; PostgreSQL reads JSON numbers as exact numerics.</summary>
    internal static Task InsertAsync<T>(DbSession s, string table, IReadOnlyList<T> rows)
    {
        var columns = string.Join(", ", typeof(T).GetProperties().Select(p => JsonNamingPolicy.SnakeCaseLower.ConvertName(p.Name)));
        return rows.Count == 0 ? Task.CompletedTask
            : s.ExecuteAsync($"INSERT INTO {table} ({columns}) SELECT {columns} FROM jsonb_populate_recordset(NULL::{table}, @rows::jsonb)", ("rows", JsonSerializer.Serialize(rows, Json)));
    }
}
