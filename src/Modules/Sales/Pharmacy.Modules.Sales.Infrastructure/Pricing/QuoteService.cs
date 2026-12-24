using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Pricing;

/// <param name="CartId">A UUID the POS creates for each new cart; needed only for a manager override.</param>
/// <param name="ApprovedDiscountPercent">The percentage the manager approved with <paramref name="OverrideId"/>.</param>
public sealed record QuoteInput(
    IReadOnlyList<CartLineInput?>? Lines, DiscountInput? InvoiceDiscount, Guid? CartId, Guid? OverrideId, decimal? ApprovedDiscountPercent);

/// <param name="CartLine">Index of the submitted line.</param>
public sealed record QuoteLine(
    int CartLine, Guid MedicineId, string TradeNameEn, string? TradeNameAr, string Unit, int Quantity, int QuantityBaseUnits, decimal UnitPrice,
    decimal GrossAmount, decimal LineDiscountAmount, decimal InvoiceDiscountShare, decimal NetAmount, decimal TaxRatePercent, decimal TaxAmount, decimal TotalAmount);

/// <summary>What the POS sends to <c>POST /branches/{branchId}/auth/override</c> so that a manager can approve the discount.</summary>
/// <param name="ContextHash">Null when the cart was sent without a cart id.</param>
public sealed record RequiredOverride(string Permission, string ContextType, decimal ApprovedDiscountPercent, string? ContextHash);

/// <param name="DiscountPercent">The highest percentage of a line or of the whole cart, compared with the limit.</param>
/// <param name="RequiredOverride">Null when no approval is needed, or when the submitted override is valid.</param>
/// <param name="Warnings">Codes of problems that do not prevent a quote: <c>SALES.OVERRIDE_INVALID</c>.</param>
public sealed record Quote(
    bool PricesIncludeTax, IReadOnlyList<QuoteLine> Lines, decimal GrossAmount, decimal LineDiscountTotal, decimal InvoiceDiscountAmount,
    decimal NetAmount, decimal TaxAmount, decimal TotalAmount, decimal DiscountPercent, decimal DiscountLimitPercent,
    RequiredOverride? RequiredOverride, IReadOnlyList<string> Warnings);

/// <summary>The price of a cart without selling it (US-06-04). Nothing is stored.</summary>
public sealed class QuoteService(Db db, CartReader carts, DiscountApprovals approvals, ISettingsReader settings)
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

        var items = cart.Value!.Items;
        var priced = PricingCalculator.Calculate(
            [.. items.Select(i => i.AtCatalogPrice())], cart.Value.InvoiceDiscount, await settings.GetAsync(PharmacySettings.PricesIncludeTax, actor.OrganizationId, null, ct));
        if (!priced.IsSuccess)
        {
            return Result<Quote>.Failure(priced.Error!);
        }

        var p = priced.Value!;
        var limits = await approvals.LimitsAsync(actor, ct);
        var limit = DiscountLimits.For(actor.Roles, limits);
        var refusal = p.DiscountPercent <= limit ? null
            : input.OverrideId is null ? SalesErrors.DiscountLimitExceeded
            : await TryOverrideAsync(actor, branchId, p.DiscountPercent, input, limits, ct);
        var required = refusal is null ? null : new RequiredOverride(DiscountApprovals.Permission, OverrideContexts.DiscountAboveLimit, p.DiscountPercent,
            input.CartId is { } cartId ? DiscountOverrideContext.Hash(cartId, p.DiscountPercent) : null);
        return Result<Quote>.Success(new Quote(
            p.PricesIncludeTax, [.. p.Lines.Select(l => ToLine(l, items[l.CartLine]))], p.Gross, p.LineDiscounts, p.InvoiceDiscount, p.Net, p.Tax, p.Total,
            p.DiscountPercent, limit, required, refusal == SalesErrors.OverrideInvalid ? [refusal.Code] : []));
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

    private static QuoteLine ToLine(PricedLine line, CartItem item) => new(
        line.CartLine, item.Medicine.Id, item.Medicine.TradeNameEn, item.Medicine.TradeNameAr, item.Unit, line.Quantity, item.QuantityBaseUnits, line.UnitPrice,
        line.Gross, line.LineDiscount, line.InvoiceDiscountShare, line.Net, line.TaxRatePercent, line.Tax, line.Total);
}
