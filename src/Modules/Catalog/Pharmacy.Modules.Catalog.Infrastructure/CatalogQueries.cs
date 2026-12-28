using System.Data.Common;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Catalog.Domain;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;
using Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

namespace Pharmacy.Modules.Catalog.Infrastructure;

public sealed class CatalogQueries(Db db) : ICatalogQueries
{
    /// <summary>
    /// Columns and joins of the price that applies in branch @b (null = organization price): columns <c>pack_price</c> and
    /// <c>base_unit_price</c>. An override replaces both, so its missing unit price is derived from its own pack price.
    /// </summary>
    internal const string PriceColumns = "COALESCE(bp.pack_price, p.pack_price) AS pack_price, CASE WHEN bp.medicine_id IS NULL THEN p.base_unit_price ELSE bp.base_unit_price END AS base_unit_price";
    internal const string PriceJoins = """
        JOIN catalog.medicine_prices p ON p.organization_id = m.organization_id AND p.medicine_id = m.id
        LEFT JOIN catalog.branch_medicine_prices bp ON bp.organization_id = m.organization_id AND bp.medicine_id = m.id AND bp.branch_id = @b::uuid
        """;

    public async Task<IReadOnlyDictionary<Guid, CatalogMedicine>> GetMedicinesAsync(
        Guid organizationId, Guid? branchId, IReadOnlyCollection<Guid> medicineIds, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        await using var s = transaction is null ? await db.OpenAsync(cancellationToken) : DbSession.Join(transaction, cancellationToken);
        (string, object?)[] parameters = [("o", organizationId), ("b", branchId), ("ids", medicineIds.ToArray())];
        var ingredients = (await s.QueryAsync("""
            SELECT i.medicine_id, a.id, a.name_en, a.name_ar, i.strength_value, i.strength_unit
            FROM catalog.medicine_ingredients i JOIN catalog.active_ingredients a ON a.id = i.active_ingredient_id
            WHERE i.organization_id = @o AND i.medicine_id = ANY(@ids) ORDER BY i.sort_order, a.normalized_name_en
            """, r => (MedicineId: r.GetGuid(0), Item: new CatalogIngredient(r.GetGuid(1), r.GetString(2), r.Get<string>("name_ar"), r.GetDecimal(4), r.GetString(5))), parameters))
            .ToLookup(i => i.MedicineId, i => i.Item);

        return (await s.QueryAsync($"""
            SELECT m.*, c.name_en AS category_en, c.name_ar AS category_ar, f.name_en AS form_en, f.name_ar AS form_ar, t.code AS tax_code, t.rate_percent, {PriceColumns}
            FROM catalog.medicines m
            JOIN catalog.medicine_categories c ON c.id = m.category_id
            JOIN catalog.dosage_forms f ON f.id = m.dosage_form_id
            JOIN catalog.tax_categories t ON t.id = m.tax_category_id
            {PriceJoins}
            WHERE m.organization_id = @o AND m.id = ANY(@ids)
            """, r => Map(r, [.. ingredients[r.Get<Guid>("id")]]), parameters)).ToDictionary(m => m.Id);
    }

    public async Task<IReadOnlyList<Guid>> FindIdsAsync(Guid organizationId, string? search, Guid? categoryId, CancellationToken cancellationToken)
    {
        var typed = Barcode.Clean(search);
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("SELECT m.id FROM catalog.medicines m WHERE m.organization_id = @o AND " + MedicineList.InCategory + """
             AND (@word::text IS NULL OR m.search_text LIKE @word OR m.code = @code
                  OR EXISTS (SELECT 1 FROM catalog.medicine_barcodes b WHERE b.organization_id = @o AND b.medicine_id = m.id AND b.normalized_code = @barcode))
            ORDER BY m.normalized_name_en, m.id
            """, r => r.GetGuid(0), ("o", organizationId), ("category", categoryId), ("word", search.Normalized() is { } word ? $"% {LikePattern.Escape(word)}%" : null),
            ("code", typed.ToUpperInvariant()), ("barcode", Barcode.Normalize(typed)));
    }

    public async Task<IReadOnlyDictionary<string, Guid>> FindByCodesAsync(Guid organizationId, IReadOnlyCollection<string> codes, CancellationToken cancellationToken)
    {
        var typed = codes.Distinct().Select(c => (Text: c, Code: Barcode.Clean(c).ToUpperInvariant(), Barcode: Barcode.Normalize(Barcode.Clean(c)))).ToList();
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("""
            SELECT t.text, COALESCE(m.id, b.medicine_id) FROM unnest(@texts, @codes, @barcodes) AS t (text, code, barcode)
            LEFT JOIN catalog.medicines m ON m.organization_id = @o AND m.code = t.code
            LEFT JOIN catalog.medicine_barcodes b ON b.organization_id = @o AND b.normalized_code = t.barcode
            WHERE m.id IS NOT NULL OR b.medicine_id IS NOT NULL
            """, r => (Text: r.GetString(0), Id: r.GetGuid(1)), ("texts", typed.Select(t => t.Text).ToArray()), ("codes", typed.Select(t => t.Code).ToArray()),
            ("barcodes", typed.Select(t => t.Barcode).ToArray()), ("o", organizationId))).ToDictionary(m => m.Text, m => m.Id);
    }

    public async Task<IReadOnlyDictionary<Guid, int>> GetDefaultMinStocksAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("SELECT id, default_min_stock FROM catalog.medicines WHERE organization_id = @o AND status = 'Active' AND default_min_stock IS NOT NULL",
            r => (Id: r.GetGuid(0), Min: r.GetInt32(1)), ("o", organizationId))).ToDictionary(m => m.Id, m => m.Min);
    }

    public async Task<IReadOnlySet<Guid>> GetInactiveIdsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("SELECT id FROM catalog.medicines WHERE organization_id = @o AND status <> 'Active'", r => r.GetGuid(0), ("o", organizationId))).ToHashSet();
    }

    public async Task<Guid?> FindByBarcodeAsync(Guid organizationId, string barcode, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await BarcodeService.FindMedicineIdAsync(s, organizationId, barcode);
    }

    private static CatalogMedicine Map(NpgsqlDataReader r, IReadOnlyList<CatalogIngredient> ingredients)
    {
        var (packSize, split) = (r.Get<int>("pack_size"), r.Get<bool>("allow_split_pack"));
        var price = new PackPrice(r.Get<decimal>("pack_price"), r.Get<decimal?>("base_unit_price"));
        return new CatalogMedicine
        {
            Id = r.Get<Guid>("id"),
            Code = r.Get<string>("code")!,
            TradeNameEn = r.Get<string>("trade_name_en")!,
            TradeNameAr = r.Get<string>("trade_name_ar"),
            StrengthText = r.Get<string>("strength_text"),
            CategoryId = r.Get<Guid>("category_id"),
            CategoryNameEn = r.Get<string>("category_en")!,
            CategoryNameAr = r.Get<string>("category_ar"),
            DosageFormNameEn = r.Get<string>("form_en")!,
            DosageFormNameAr = r.Get<string>("form_ar"),
            IsActive = r.Get<string>("status") == "Active",
            PrescriptionClass = r.Get<string>("prescription_class")!,
            StorageCondition = r.Get<string>("storage_condition")!,
            PackSize = packSize,
            AllowSplitPack = split,
            BaseUnitNameEn = r.Get<string>("base_unit_name_en")!,
            BaseUnitNameAr = r.Get<string>("base_unit_name_ar"),
            DefaultMinStock = r.Get<int?>("default_min_stock"),
            TaxCategoryId = r.Get<Guid>("tax_category_id"),
            TaxCategoryCode = r.Get<string>("tax_code")!,
            TaxRatePercent = r.Get<decimal>("rate_percent"),
            PackPrice = price.Pack,
            BaseUnitPrice = price.UnitPrice(packSize, split),
            ActiveIngredients = ingredients,
            LastPurchaseCost = r.Get<decimal?>("last_purchase_cost"),
        };
    }
}
