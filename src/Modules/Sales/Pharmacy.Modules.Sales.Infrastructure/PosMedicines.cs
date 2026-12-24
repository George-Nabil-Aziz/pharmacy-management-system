using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure;

/// <summary>What the POS shows of a medicine and needs to put it in the cart, with the prices of the branch.</summary>
/// <param name="SellableQuantity">Base units that can be sold in the branch now; 0 is "out of stock". Only the sale itself decides (FR-06-009).</param>
public sealed record PosMedicine(
    Guid Id, string Code, string TradeNameEn, string? TradeNameAr, string? StrengthText, string DosageFormNameEn, string? DosageFormNameAr,
    int PackSize, bool AllowSplitPack, string BaseUnitNameEn, string? BaseUnitNameAr, decimal PackPrice, decimal? BaseUnitPrice, decimal TaxRatePercent,
    bool RequiresPrescription, bool IsControlled, int SellableQuantity, DateOnly? NearestExpiry);

/// <summary>Medicine search and barcode lookup at the POS (US-06-01, US-06-02).</summary>
public sealed class PosMedicines(IMedicineSearch search, ICatalogQueries catalog, IInventoryLedger inventory, IInventoryAllocation allocation)
{
    private const int MaxResults = 20;

    public async Task<Result<IReadOnlyList<PosMedicine>>> SearchAsync(Actor actor, Guid branchId, string? query, int? limit, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var errors = new List<(string, string)>();
        if (Text.Clean(query) is not { Length: >= 2 and <= 100 }) errors.Add(("q", "COMMON.SEARCH_LENGTH_INVALID"));
        if (limit is < 1 or > MaxResults) errors.Add(("limit", "COMMON.OUT_OF_RANGE"));
        if (errors.Count > 0)
        {
            return Result<IReadOnlyList<PosMedicine>>.Failure(Errors.Validation([.. errors]));
        }

        var ids = await search.FindActiveAsync(actor.OrganizationId, query!, limit ?? MaxResults, ct);
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, branchId, ids, null, ct);
        var stock = await StockAsync(actor, branchId, ids, ct);
        return Result<IReadOnlyList<PosMedicine>>.Success([.. ids.Where(medicines.ContainsKey).Select(id => ToPos(medicines[id], stock))]);
    }

    public async Task<Result<PosMedicine>> FindByBarcodeAsync(Actor actor, Guid branchId, string code, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(code);
        code = code.Trim();
        if (code.Length is < 6 or > 64 || code.Any(c => c is < ' ' or > '~'))
        {
            return Result<PosMedicine>.Failure(Errors.Validation(("code", "SALES.BARCODE_INVALID")));
        }

        if (await catalog.FindByBarcodeAsync(actor.OrganizationId, code, ct) is not { } id)
        {
            return Result<PosMedicine>.Failure(SalesErrors.BarcodeNotFound);
        }

        var medicine = (await catalog.GetMedicinesAsync(actor.OrganizationId, branchId, [id], null, ct)).GetValueOrDefault(id);
        return medicine is { IsActive: true } ? Result<PosMedicine>.Success(ToPos(medicine, await StockAsync(actor, branchId, [id], ct))) : Result<PosMedicine>.Failure(SalesErrors.MedicineNotSellable);
    }

    /// <summary>The active ones of these medicines.</summary>
    internal async Task<IReadOnlyDictionary<Guid, PosMedicine>> FindAsync(Actor actor, Guid branchId, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var found = await catalog.GetMedicinesAsync(actor.OrganizationId, branchId, ids, null, ct);
        var stock = await StockAsync(actor, branchId, ids, ct);
        return found.Values.Where(m => m.IsActive).ToDictionary(m => m.Id, m => ToPos(m, stock));
    }

    private async Task<IReadOnlyDictionary<Guid, SellableStock>> StockAsync(Actor actor, Guid branchId, IReadOnlyCollection<Guid> medicineIds, CancellationToken ct)
        => await allocation.GetSellableAsync(await inventory.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct), medicineIds, ct);

    private static PosMedicine ToPos(CatalogMedicine m, IReadOnlyDictionary<Guid, SellableStock> stock) => new(
        m.Id, m.Code, m.TradeNameEn, m.TradeNameAr, m.StrengthText, m.DosageFormNameEn, m.DosageFormNameAr, m.PackSize, m.AllowSplitPack, m.BaseUnitNameEn, m.BaseUnitNameAr,
        m.PackPrice, m.BaseUnitPrice, m.TaxRatePercent, m.RequiresPrescription, m.IsControlled,
        stock.GetValueOrDefault(m.Id)?.Quantity ?? 0, stock.GetValueOrDefault(m.Id)?.NearestExpiry);
}
