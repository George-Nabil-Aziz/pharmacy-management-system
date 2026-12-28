using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <param name="ReturnableQuantityBaseUnits">Sold minus returned; a return that waits for an approval counts as returned.</param>
/// <param name="RefundAmount">With tax, when everything returnable comes back.</param>
public sealed record ReturnableBatchView(Guid AllocationId, string BatchNumber, DateOnly ExpiryDate, int QuantityBaseUnits, int ReturnableQuantityBaseUnits, decimal RefundAmount);

public sealed record ReturnableLine(
    Guid SaleLineId, int LineNumber, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, bool IsControlled, int PackSize, string BaseUnitNameEn, string? BaseUnitNameAr,
    int QuantityBaseUnits, int ReturnableQuantityBaseUnits, decimal RefundAmount, IReadOnlyList<ReturnableBatchView> Batches);

/// <summary>What can still be returned of a sale, and what a return of all of it would refund (US-06-21-AC1).</summary>
/// <param name="ReturnableUntil">Last business date without an approval.</param>
/// <param name="Refunds">Default refunds: cash first.</param>
public sealed record Returnable(
    Guid SaleId, string InvoiceNumber, DateOnly BusinessDate, DateOnly ReturnableUntil, bool OutOfWindow, IReadOnlyList<ReturnableLine> Lines, decimal RefundTotal, IReadOnlyList<SuggestedRefund> Refunds);

public sealed record ReturnQuoteInput(IReadOnlyList<ReturnLineInput?>? Lines);

public sealed record ReturnQuoteLine(Guid SaleLineId, Guid AllocationId, string BatchNumber, DateOnly ExpiryDate, int QuantityBaseUnits, decimal RefundAmount, decimal TaxRefundAmount);

/// <summary>The refund of chosen quantities.</summary>
/// <param name="OtherReturnsTotal">Refunds of the other returns of the sale, waiting ones included. The approval limit is for all of them together.</param>
/// <param name="RefundableCards">The cards of the sale with what can still go back to each; a refund by card is divided over them in this order (FR-06-050).</param>
/// <param name="ApprovalReasons"><c>AmountAboveThreshold</c>, <c>OutsideWindow</c>, <c>ControlledMedicine</c>; empty when no approval is needed.</param>
/// <param name="RequiredOverride">For an approval at the POS. Null when none is needed.</param>
public sealed record ReturnQuote(
    IReadOnlyList<ReturnQuoteLine> Lines, decimal RefundTotal, decimal TaxRefundTotal, decimal OtherReturnsTotal, IReadOnlyList<SuggestedRefund> Refunds, IReadOnlyList<RefundableCard> RefundableCards, IReadOnlyList<string> ApprovalReasons, SaleOverrideRequest? RequiredOverride);

/// <summary>Reads only: what a return would be. The return itself calculates everything again under the lock of the sale.</summary>
public sealed class ReturnQuotes(Db db, ISettingsReader settings, CashLedger cash)
{
    private sealed record Sale(string InvoiceNumber, string Status, DateOnly BusinessDate);

    public async Task<Result<Returnable>> ReturnableAsync(Actor actor, Guid branchId, Guid saleId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var window = await settings.GetAsync(PharmacySettings.ReturnWindowDays, actor.OrganizationId, null, ct);
        await using var s = await db.OpenAsync(ct);
        var found = await FindAsync(s, actor, branchId, saleId);
        if (!found.IsSuccess)
        {
            return Result<Returnable>.Failure(found.Error!);
        }

        var (sale, content) = found.Value;
        var everything = content.Lines.Where(l => l.Returnable > 0).Select(l => new ReturnLineInput(l.Id, l.Returnable)).ToList();
        var plan = ReturnPlan.Create(content, everything);
        if (!plan.IsSuccess)
        {
            return Result<Returnable>.Failure(plan.Error!);
        }

        var refunds = plan.Value!.Lines.ToDictionary(l => l.Batch.AllocationId, l => l.Refund.Amount);
        var until = sale.BusinessDate.AddDays(window);
        return Result<Returnable>.Success(new Returnable(
            saleId, sale.InvoiceNumber, sale.BusinessDate, until, cash.BusinessDateNow(actor, branchId) > until,
            [.. content.Lines.Select(l => new ReturnableLine(
                l.Id, l.LineNumber, l.MedicineId, l.MedicineNameEn, l.MedicineNameAr, l.IsControlled, l.PackSize, l.BaseUnitNameEn, l.BaseUnitNameAr, l.Sold.Quantity, l.Returnable,
                l.Batches.Sum(b => refunds.GetValueOrDefault(b.AllocationId)),
                [.. l.Batches.Select(b => new ReturnableBatchView(b.AllocationId, b.BatchNumber, b.ExpiryDate, b.Quantity, b.Returnable, refunds.GetValueOrDefault(b.AllocationId)))]))],
            plan.Value.RefundTotal, ReturnRules.Suggest(plan.Value.RefundTotal, content.Payments, content.Refunded)));
    }

    public async Task<Result<ReturnQuote>> QuoteAsync(Actor actor, Guid branchId, Guid saleId, ReturnQuoteInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (ReturnPlan.Check(input.Lines) is { } invalid)
        {
            return Result<ReturnQuote>.Failure(invalid);
        }

        var window = await settings.GetAsync(PharmacySettings.ReturnWindowDays, actor.OrganizationId, null, ct);
        var threshold = await settings.GetAsync(PharmacySettings.ReturnApprovalThresholdAmount, actor.OrganizationId, branchId, ct);
        await using var s = await db.OpenAsync(ct);
        var found = await FindAsync(s, actor, branchId, saleId);
        if (!found.IsSuccess)
        {
            return Result<ReturnQuote>.Failure(found.Error!);
        }

        var (sale, content) = found.Value;
        var created = ReturnPlan.Create(content, [.. input.Lines!.OfType<ReturnLineInput>()]);
        if (created.Value is not { } plan)
        {
            return Result<ReturnQuote>.Failure(created.Error!);
        }

        var reasons = ReturnRules.ApprovalReasons(plan.RefundTotal, plan.OtherReturnsTotal, threshold, cash.BusinessDateNow(actor, branchId) > sale.BusinessDate.AddDays(window), plan.HasControlledMedicine);
        return Result<ReturnQuote>.Success(new ReturnQuote(
            [.. plan.Lines.Select(l => new ReturnQuoteLine(l.SaleLine.Id, l.Batch.AllocationId, l.Batch.BatchNumber, l.Batch.ExpiryDate, l.Quantity, l.Refund.Amount, l.Refund.Tax))],
            plan.RefundTotal, plan.TaxRefundTotal, plan.OtherReturnsTotal, ReturnRules.Suggest(plan.RefundTotal, content.Payments, content.Refunded),
            ReturnRules.CardsLeft(content.Payments, content.Refunded), reasons, reasons.Count > 0 ? plan.RequiredOverride(saleId) : null));
    }

    private static async Task<Result<(Sale Sale, ReturnableSale Content)>> FindAsync(DbSession s, Actor actor, Guid branchId, Guid saleId)
    {
        var sale = await s.FirstAsync("SELECT invoice_number, status, business_date FROM sales.sales WHERE organization_id = @o AND branch_id = @b AND id = @id",
            r => new Sale(r.GetString(0), r.GetString(1), r.GetFieldValue<DateOnly>(2)), ("o", actor.OrganizationId), ("b", branchId), ("id", saleId));
        return sale is null ? Result<(Sale, ReturnableSale)>.Failure(SalesErrors.SaleNotFound)
            : sale.Status is "Voided" or "Returned" ? Result<(Sale, ReturnableSale)>.Failure(SalesErrors.NotReturnable)
            : Result<(Sale, ReturnableSale)>.Success((sale, await ReturnableSale.ReadAsync(s, actor.OrganizationId, saleId)));
    }
}
