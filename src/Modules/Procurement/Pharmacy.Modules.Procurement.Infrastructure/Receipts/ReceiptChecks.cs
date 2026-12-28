using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Procurement.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Orders;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <summary>The settings a posting depends on.</summary>
internal sealed record ReceiptRules(bool AllowWithoutPurchaseOrder, int MinimumShelfLifeDays, decimal OverReceiptTolerancePercent)
{
    /// <summary>Uses its own connection, so call it before opening the transaction.</summary>
    public static async Task<ReceiptRules> LoadAsync(ISettingsReader settings, Actor actor, Guid branchId, CancellationToken ct) => new(
        await settings.GetAsync(PharmacySettings.AllowReceiptWithoutPurchaseOrder, actor.OrganizationId, branchId, ct),
        await settings.GetAsync(PharmacySettings.MinRemainingShelfLifeDaysOnReceipt, actor.OrganizationId, branchId, ct),
        await settings.GetAsync(PharmacySettings.OverReceiptTolerancePercent, actor.OrganizationId, branchId, ct));
}

/// <summary>A line below the minimum shelf life. <paramref name="Line"/> is its position, from 0.</summary>
public sealed record ShortShelfLife(int Line, Guid LineId, int RemainingDays, int MinimumDays, bool HasReason);

/// <summary>Whether a draft may be posted on a business date. Checked again by the posting, because the date, the medicines and the settings may have changed since the draft was saved (FR-05-015).</summary>
internal static class ReceiptChecks
{
    /// <summary>What no permission can override, or null.</summary>
    public static Error? Blocking(ReceiptView receipt, ReceiptRules rules, DateOnly businessDate)
    {
        if (!rules.AllowWithoutPurchaseOrder && receipt.PurchaseOrder is null)
        {
            return ReceiptErrors.PurchaseOrderRequired;
        }

        if (receipt.Supplier.Status != "Active")
        {
            return ReceiptErrors.SupplierInactive;
        }

        if (receipt.Lines.Count == 0)
        {
            return ReceiptErrors.NoLines;
        }

        var expiryDates = receipt.Lines.ToLookup(BatchOf, l => l.ExpiryDate);
        var problems = new List<(string, Error)>();
        foreach (var (i, line) in receipt.Lines.Index())
        {
            if (!line.Medicine.IsActive) problems.Add(($"lines[{i}].medicineId", ReceiptErrors.MedicineInactive));
            if (line.Medicine.PackSize != line.PackSize) problems.Add(($"lines[{i}].medicineId", ReceiptErrors.PackSizeChanged));
            if (Check(line, rules, businessDate) == ShelfLifeResult.Expired) problems.Add(($"lines[{i}].expiryDate", ReceiptErrors.BatchExpired));
            if (expiryDates[BatchOf(line)].Any(d => d != line.ExpiryDate)) problems.Add(($"lines[{i}].expiryDate", ReceiptErrors.ExpiryConflict));
        }

        return ReceiptErrors.Combine(problems) ?? OrderReceiving.CheckPosting(receipt, rules.OverReceiptTolerancePercent);
    }

    /// <summary>The lines that need an override (FR-05-014).</summary>
    public static IReadOnlyList<ShortShelfLife> ShortDated(ReceiptView receipt, ReceiptRules rules, DateOnly businessDate)
        => [.. receipt.Lines.Index().Where(l => Check(l.Item, rules, businessDate) == ShelfLifeResult.BelowMinimum)
            .Select(l => new ShortShelfLife(l.Index, l.Item.Id, ShelfLife.RemainingDays(l.Item.ExpiryDate, businessDate), rules.MinimumShelfLifeDays, l.Item.ShelfLifeOverrideReason is not null))];

    private static ShelfLifeResult Check(ReceiptLineView line, ReceiptRules rules, DateOnly businessDate) => ShelfLife.Check(line.ExpiryDate, businessDate, rules.MinimumShelfLifeDays);

    private static (Guid, string) BatchOf(ReceiptLineView line) => (line.Medicine.Id, BatchFormat.NormalizeNumber(line.BatchNumber));
}
