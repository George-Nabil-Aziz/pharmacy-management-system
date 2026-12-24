using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Pricing;

/// <param name="Type"><c>Percent</c> or <c>Amount</c>.</param>
public sealed record DiscountInput(string? Type, decimal? Value);

/// <param name="Unit"><c>Pack</c> or <c>BaseUnit</c>.</param>
public sealed record CartLineInput(Guid? MedicineId, string? Unit, int? Quantity, DiscountInput? Discount);

/// <summary>A checked cart line with the current facts of its medicine.</summary>
public sealed record CartItem(CatalogMedicine Medicine, string Unit, int Quantity, Discount? Discount)
{
    public const string Pack = "Pack";
    public const string BaseUnit = "BaseUnit";

    public int QuantityBaseUnits => Unit == Pack ? Quantity * Medicine.PackSize : Quantity;

    /// <summary>The line at the catalog price of the branch.</summary>
    public CartLine AtCatalogPrice() => new([new PricePart(Unit == Pack ? Medicine.PackPrice : Medicine.BaseUnitPrice!.Value, Quantity)], Medicine.TaxRatePercent, Discount);
}

public sealed record Cart(IReadOnlyList<CartItem> Items, Discount? InvoiceDiscount);
