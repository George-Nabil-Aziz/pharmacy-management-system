using Pharmacy.BuildingBlocks.Application;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Infrastructure.Invoices;

/// <summary>The accepted differences of the organization.</summary>
internal sealed record InvoiceTolerances(decimal PricePercent, decimal TotalAmount)
{
    /// <summary>Uses its own connection, so call it before opening the transaction.</summary>
    public static async Task<InvoiceTolerances> LoadAsync(ISettingsReader settings, Actor actor, Guid branchId, CancellationToken ct) => new(
        await settings.GetAsync(PharmacySettings.InvoicePriceTolerancePercent, actor.OrganizationId, branchId, ct),
        await settings.GetAsync(PharmacySettings.InvoiceTotalToleranceAmount, actor.OrganizationId, branchId, ct));
}

/// <param name="Difference">Why the line is flagged: <c>Price</c>, <c>Discount</c> or <c>Both</c>.</param>
public sealed record InvoiceLineMatch(Guid LineId, decimal ReceiptUnitCostPerPack, decimal? PoUnitCostPerPack, decimal? PriceVariancePercent, bool IsFlagged, string? Difference);

/// <summary>What the matching finds with the present settings (FR-05-039). With a variance the posting needs a reason and the permission to approve it.</summary>
/// <param name="TotalDifference">The total of the supplier minus the calculated one.</param>
public sealed record InvoiceMatch(
    bool HasVariance, decimal TotalDifference, bool IsTotalFlagged, decimal PriceTolerancePercent, decimal TotalToleranceAmount, IReadOnlyList<InvoiceLineMatch> Lines)
{
    internal static InvoiceMatch Of(InvoiceView invoice, IReadOnlyDictionary<Guid, InvoiceSource> sources, InvoiceTolerances tolerances)
    {
        var lines = invoice.Lines.Select(l =>
        {
            var source = sources[l.GoodsReceiptLineId];
            var match = InvoiceMatching.Line(l.UnitCostPerPack, l.DiscountPercent, source.ReceiptCostPerPack, source.ReceiptDiscountPercent, source.OrderCostPerPack, tolerances.PricePercent);
            return new InvoiceLineMatch(l.Id, source.ReceiptCostPerPack, source.OrderCostPerPack, match.VariancePercent, match.IsFlagged, match.Difference);
        }).ToList();
        var total = InvoiceMatching.IsTotalFlagged(invoice.SupplierStatedTotal, invoice.TotalAmount, tolerances.TotalAmount);
        return new InvoiceMatch(total || lines.Any(l => l.IsFlagged), invoice.SupplierStatedTotal - invoice.TotalAmount, total, tolerances.PricePercent, tolerances.TotalAmount, lines);
    }
}
