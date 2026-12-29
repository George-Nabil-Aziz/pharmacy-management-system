using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Pricing;

/// <param name="Type"><c>Percent</c> or <c>Amount</c>.</param>
public sealed record DiscountInput(string? Type, decimal? Value);

/// <param name="Unit"><c>Pack</c> or <c>BaseUnit</c>.</param>
/// <param name="PrescriptionItemId">The item of a prescription that the line is dispensed for (US-08-12).</param>
/// <param name="RoundingReason"><c>PackRounding</c> accepts that the pack holds more than what remains of the item (FR-08-033).</param>
/// <param name="ExplicitBatchId">The batch that the customer holds (US-06-15). It must cover the whole line; null for the first to expire.</param>
/// <param name="BatchReason">Why this batch; required with one.</param>
public sealed record CartLineInput(Guid? MedicineId, string? Unit, int? Quantity, DiscountInput? Discount, Guid? PrescriptionItemId = null, string? RoundingReason = null,
    Guid? ExplicitBatchId = null, string? BatchReason = null);

/// <summary>A checked cart line with the current facts of its medicine.</summary>
public sealed record CartItem(CatalogMedicine Medicine, string Unit, int Quantity, Discount? Discount, Guid? PrescriptionItemId = null, string? RoundingReason = null, Guid? ExplicitBatchId = null, string? BatchReason = null)
{
    public const string Pack = "Pack";
    public const string BaseUnit = "BaseUnit";

    public int QuantityBaseUnits => Unit == Pack ? Quantity * Medicine.PackSize : Quantity;

    /// <summary>Price of the branch for one pack or base unit, as the line is sold. A batch can have its own price.</summary>
    public decimal CatalogPrice => Unit == Pack ? Medicine.PackPrice : Medicine.BaseUnitPrice!.Value;
}

public sealed record Cart(IReadOnlyList<CartItem> Items, Discount? InvoiceDiscount);
