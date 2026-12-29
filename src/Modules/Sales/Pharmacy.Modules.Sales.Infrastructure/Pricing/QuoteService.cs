using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Pricing;

/// <param name="CartId">A UUID the POS creates for each new cart; needed only for a manager override.</param>
/// <param name="ApprovedDiscountPercent">The percentage the manager approved with <paramref name="OverrideId"/>.</param>
public sealed record QuoteInput(
    IReadOnlyList<CartLineInput?>? Lines, DiscountInput? InvoiceDiscount, Guid? CartId, Guid? OverrideId, decimal? ApprovedDiscountPercent);

/// <param name="CartLine">Index of the submitted line. A line whose batches have different prices gives several quote lines.</param>
/// <param name="UnitPrice">
/// Rounded to 4 decimals. When a pack is taken from batches with different prices the line is counted in base units and
/// <paramref name="GrossAmount"/> is the exact share of the pack price, which can differ by piasters from price × quantity.
/// </param>
public sealed record QuoteLine(
    int CartLine, Guid MedicineId, string TradeNameEn, string? TradeNameAr, string Unit, int Quantity, int QuantityBaseUnits, decimal UnitPrice,
    decimal GrossAmount, decimal LineDiscountAmount, decimal InvoiceDiscountShare, decimal NetAmount, decimal TaxRatePercent, decimal TaxAmount, decimal TotalAmount);

/// <summary>What the POS sends to <c>POST /branches/{branchId}/auth/override</c> so that a manager can approve the discount.</summary>
/// <param name="ContextHash">Null when the cart was sent without a cart id.</param>
public sealed record RequiredOverride(string Permission, string ContextType, decimal ApprovedDiscountPercent, string? ContextHash);

/// <summary>A cart line that cannot be served now; quantities in base units.</summary>
public sealed record QuoteShortage(int CartLine, Guid MedicineId, int Requested, int Sellable);

/// <param name="DiscountPercent">The highest percentage of a line or of the whole cart, compared with the limit.</param>
/// <param name="RequiredOverride">Null when no approval is needed, or when the submitted override is valid.</param>
/// <param name="Warnings">
/// Codes of problems that do not prevent a quote but would refuse the sale: <c>SALES.OVERRIDE_INVALID</c>,
/// <c>SALES.PRESCRIPTION_REQUIRED</c>, <c>SALES.CONTROLLED_DISPENSE_FORBIDDEN</c>, <c>IDENTITY.PERMISSION_DENIED</c> for a user who may not
/// dispense. What remains of a prescription is checked by the sale only.
/// </param>
/// <param name="Shortages">Not empty: the sale would be refused with <c>INVENTORY.INSUFFICIENT_STOCK</c>. These lines have the catalog price.</param>
public sealed record Quote(
    bool PricesIncludeTax, IReadOnlyList<QuoteLine> Lines, decimal GrossAmount, decimal LineDiscountTotal, decimal InvoiceDiscountAmount,
    decimal NetAmount, decimal TaxAmount, decimal TotalAmount, decimal DiscountPercent, decimal DiscountLimitPercent,
    RequiredOverride? RequiredOverride, IReadOnlyList<string> Warnings, IReadOnlyList<QuoteShortage> Shortages)
{
    internal static Quote Of(PricedSale sale, decimal limit, Guid? cartId, bool needsApproval, IReadOnlyList<string> warnings, IReadOnlyList<StockShortage> shortages)
    {
        var a = sale.Amounts;
        return new Quote(
            a.PricesIncludeTax, [.. sale.Lines.Zip(a.Lines, ToLine)], a.Gross, a.LineDiscounts, a.InvoiceDiscount, a.Net, a.Tax, a.Total, a.DiscountPercent, limit,
            needsApproval
                ? new RequiredOverride(DiscountApprovals.Permission, OverrideContexts.DiscountAboveLimit, a.DiscountPercent, cartId is { } id ? DiscountOverrideContext.Hash(id, a.DiscountPercent) : null)
                : null,
            warnings, [.. shortages.Select(s => new QuoteShortage(int.Parse(s.LineKey, System.Globalization.CultureInfo.InvariantCulture), s.MedicineId, s.Requested, s.Sellable))]);
    }

    private static QuoteLine ToLine(SaleLine line, PricedLine amounts) => new(
        line.CartLine, line.Item.Medicine.Id, line.Item.Medicine.TradeNameEn, line.Item.Medicine.TradeNameAr, line.Unit, amounts.Quantity, line.Part.QuantityBaseUnits, amounts.UnitPrice,
        amounts.Gross, amounts.LineDiscount, amounts.InvoiceDiscountShare, amounts.Net, amounts.TaxRatePercent, amounts.Tax, amounts.Total);
}

/// <summary>The price of a cart without selling it (US-06-04), with the batches a sale would take now. Nothing is stored or reserved.</summary>
public sealed class QuoteService(Db db, CartReader carts, DiscountApprovals approvals, ISettingsReader settings, IInventoryLedger inventory, IInventoryAllocation allocation)
{
    public async Task<Result<Quote>> QuoteAsync(Actor actor, Guid branchId, QuoteInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var cart = await carts.ReadAsync(actor, branchId, input.Lines, input.InvoiceDiscount, null, ct);
        if (!cart.IsSuccess)
        {
            return Result<Quote>.Failure(cart.Error!);
        }

        var context = await inventory.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        var allocated = await allocation.PreviewAsync(context, PricedSale.ToAllocate(cart.Value!), PricedSale.MayPickBatch(actor), ct);
        if (allocated is { Failure: { } failure, Shortages.Count: 0 })
        {
            return Result<Quote>.Failure(PricedSale.Refusal(failure, cart.Value!));
        }

        var priced = PricedSale.Create(cart.Value!, allocated.Lines, await settings.GetAsync(PharmacySettings.PricesIncludeTax, actor.OrganizationId, branchId, ct));
        if (!priced.IsSuccess)
        {
            return Result<Quote>.Failure(priced.Error!);
        }

        var percent = priced.Value!.Amounts.DiscountPercent;
        var limits = await approvals.LimitsAsync(actor, ct);
        var limit = DiscountLimits.For(actor.Roles, limits, actor.CustomRoleDiscountPercent);
        var refusal = percent <= limit ? null
            : input.OverrideId is null ? SalesErrors.DiscountLimitExceeded
            : await TryOverrideAsync(actor, branchId, percent, input, limits, ct);
        var prescription = PrescriptionRules.Refusal(actor, cart.Value!, await settings.GetAsync(PharmacySettings.EnforcePrescriptionForRxOnly, actor.OrganizationId, branchId, ct));
        return Result<Quote>.Success(Quote.Of(priced.Value!, limit, input.CartId, needsApproval: refusal is not null,
            [.. new[] { refusal == SalesErrors.OverrideInvalid ? refusal.Code : null, prescription?.Code }.OfType<string>()], allocated.Shortages));
    }

    /// <summary>The same check as in a sale, but the transaction always rolls back, so the override stays unused.</summary>
    private async Task<Error?> TryOverrideAsync(Actor actor, Guid branchId, decimal percent, QuoteInput input, IReadOnlyDictionary<string, decimal> limits, CancellationToken ct)
    {
        Error? refusal = null;
        await db.TransactAsync(async s =>
        {
            var overrideInput = new DiscountOverrideInput(input.OverrideId, input.CartId, input.ApprovedDiscountPercent);
            refusal = (await approvals.ApproveAsync(s.Transaction!, actor, branchId, percent, overrideInput, limits, Guid.CreateVersion7(), ct)).Error;
            return Result.Failure(refusal ?? SalesErrors.OverrideInvalid);
        }, ct);
        return refusal;
    }
}
