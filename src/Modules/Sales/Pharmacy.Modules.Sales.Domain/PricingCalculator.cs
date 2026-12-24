using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Sales.Domain;

public enum DiscountType
{
    Percent,
    Amount,
}

public sealed record Discount(DiscountType Type, decimal Value);

/// <summary>A quantity sold at one price.</summary>
/// <param name="PriceQuantity">How many the price is for: 1, or the pack size when base units are sold at the price of a pack (<see cref="BatchPricing"/>).</param>
public sealed record PricePart(decimal UnitPrice, int Quantity, int PriceQuantity = 1);

/// <param name="Parts">One part, or one per distinct price when the batches of the line have different prices (BR-06-033).</param>
public sealed record CartLine(IReadOnlyList<PricePart> Parts, decimal TaxRatePercent, Discount? Discount = null);

/// <summary>One sale line with its amounts: one per <see cref="PricePart"/>, in the order of the cart.</summary>
/// <param name="CartLine">Index of the cart line it comes from.</param>
/// <param name="DiscountExTax">Both discounts without tax, for reports on sales excluding tax.</param>
public sealed record PricedLine(
    int CartLine, decimal UnitPrice, int Quantity, decimal Gross, decimal LineDiscount, decimal InvoiceDiscountShare, decimal DiscountExTax,
    decimal Net, decimal TaxRatePercent, decimal Tax, decimal Total);

/// <param name="DiscountPercent">
/// The highest percentage that needs approval: of one line or of the whole sale (BR-06-009), rounded up to 2 decimals.
/// </param>
public sealed record PricedCart(
    bool PricesIncludeTax, IReadOnlyList<PricedLine> Lines, decimal Gross, decimal LineDiscounts, decimal InvoiceDiscount,
    decimal Net, decimal Tax, decimal Total, decimal DiscountPercent);

/// <summary>All money of a sale (SPEC-06 §7.2). The quote and the sale use it, so they cannot differ.</summary>
public static class PricingCalculator
{
    /// <summary>Fails with 400 and the field (<c>lines[i].discount</c>, <c>invoiceDiscount</c>) when a discount is not possible.</summary>
    public static Result<PricedCart> Calculate(IReadOnlyList<CartLine> cart, Discount? invoiceDiscount, bool pricesIncludeTax)
    {
        ArgumentNullException.ThrowIfNull(cart);
        var invalid = new Dictionary<string, string[]>();
        var parts = new List<(int CartLine, PricePart Part, decimal Gross, decimal Discount)>();
        var (exactDiscounts, highestPercent) = (0m, 0m);
        for (var i = 0; i < cart.Count; i++)
        {
            var (line, index) = (cart[i], i);
            decimal[] gross = [.. line.Parts.Select(p => Round(p.UnitPrice * p.Quantity / p.PriceQuantity))];
            var lineGross = gross.Sum();
            if (!IsPossible(line.Discount, lineGross))
            {
                invalid[$"lines[{i}].discount"] = ["SALES.DISCOUNT_INVALID"];
                continue;
            }

            var discounts = line.Discount switch
            {
                null => new decimal[gross.Length],
                { Type: DiscountType.Percent } percent => [.. gross.Select(g => Round(g * percent.Value / 100))],
                var amount => Distribute(amount.Value, gross),
            };
            parts.AddRange(line.Parts.Select((part, p) => (index, part, gross[p], discounts[p])));
            exactDiscounts += ExactAmount(line.Discount, lineGross);
            highestPercent = Math.Max(highestPercent, Percent(ExactAmount(line.Discount, lineGross), lineGross));
        }

        decimal[] nets = [.. parts.Select(p => p.Gross - p.Discount)];
        var netTotal = nets.Sum();
        if (invalid.Count == 0 && !IsPossible(invoiceDiscount, netTotal))
        {
            invalid["invoiceDiscount"] = ["SALES.DISCOUNT_INVALID"];
        }

        if (invalid.Count > 0)
        {
            return Result<PricedCart>.Failure(new Error("COMMON.VALIDATION_FAILED", "A discount is not valid.", ErrorKind.Validation, invalid));
        }

        var invoiceAmount = Round(ExactAmount(invoiceDiscount, netTotal));
        var shares = Distribute(invoiceAmount, nets);
        PricedLine[] lines = [.. parts.Select((p, i) => PriceLine(p.CartLine, p.Part, p.Gross, p.Discount, shares[i], cart[p.CartLine].TaxRatePercent, pricesIncludeTax))];

        var grossTotal = lines.Sum(l => l.Gross);
        exactDiscounts += ExactAmount(invoiceDiscount, grossTotal - exactDiscounts);
        highestPercent = Math.Max(highestPercent, Percent(exactDiscounts, grossTotal));
        return Result<PricedCart>.Success(new PricedCart(
            pricesIncludeTax, lines, grossTotal, lines.Sum(l => l.LineDiscount), invoiceAmount,
            lines.Sum(l => l.Net), lines.Sum(l => l.Tax), lines.Sum(l => l.Total), Math.Ceiling(highestPercent * 100) / 100));
    }

    private static PricedLine PriceLine(int cartLine, PricePart part, decimal gross, decimal discount, decimal share, decimal rate, bool pricesIncludeTax)
    {
        var discounted = gross - discount - share;
        var tax = Round(discounted * rate / (pricesIncludeTax ? 100 + rate : 100));
        var (net, total) = pricesIncludeTax ? (discounted - tax, discounted) : (discounted, discounted + tax);
        var discountExTax = pricesIncludeTax ? Round((discount + share) * 100 / (100 + rate)) : discount + share;
        return new PricedLine(cartLine, Money.RoundUnit(part.UnitPrice / part.PriceQuantity), part.Quantity, gross, discount, share, discountExTax, net, rate, tax, total);
    }

    /// <summary>VR-06-009 to VR-06-011.</summary>
    private static bool IsPossible(Discount? discount, decimal amount)
        => discount is null
            || (decimal.Round(discount.Value, 2) == discount.Value
                && (discount.Type == DiscountType.Percent ? discount.Value is >= 0 and <= 100 : discount.Value >= 0.01m && discount.Value <= amount));

    // Limits are checked before rounding to piasters: 5% of 171.10 is 8.56, which would otherwise count as 5.01%.
    private static decimal ExactAmount(Discount? discount, decimal amount)
        => discount is null ? 0 : discount.Type == DiscountType.Percent ? amount * discount.Value / 100 : discount.Value;

    private static decimal Percent(decimal discount, decimal amount) => amount == 0 ? 0 : Math.Min(100, discount * 100 / amount);

    /// <summary>
    /// Splits an amount pro rata, so that the shares add up to it exactly (BR-06-008). The rounding difference goes to the
    /// largest line, the first of equal ones; when it must be taken away, equal lines give from the last (US-06-06-AC2).
    /// What that line cannot take without a negative share or net goes to the next largest one.
    /// </summary>
    internal static decimal[] Distribute(decimal amount, decimal[] weights)
    {
        var total = weights.Sum();
        if (total == 0)
        {
            return new decimal[weights.Length];
        }

        decimal[] shares = [.. weights.Select(w => Round(amount * w / total))];
        var difference = amount - shares.Sum();
        var indexes = Enumerable.Range(0, weights.Length);
        foreach (var i in (difference < 0 ? indexes.Reverse() : indexes).OrderByDescending(i => weights[i]))
        {
            var share = Math.Clamp(shares[i] + difference, 0, weights[i]);
            difference -= share - shares[i];
            shares[i] = share;
        }

        return shares;
    }

    private static decimal Round(decimal amount) => Money.Of(amount).RoundToDocument().Amount;
}
