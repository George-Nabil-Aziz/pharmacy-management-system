using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <summary>Reads medicines with everything that belongs to them.</summary>
internal static class MedicineReader
{
    private const string Sql = """
        SELECT m.*, m.xmin::text AS etag, p.pack_price, p.base_unit_price,
               c.name_en AS category_en, c.name_ar AS category_ar, f.name_en AS form_en, f.name_ar AS form_ar,
               mf.name_en AS manufacturer_en, mf.name_ar AS manufacturer_ar, t.name_en AS tax_en, t.name_ar AS tax_ar, t.rate_percent,
               (SELECT count(*)::integer FROM catalog.medicine_alternatives a WHERE a.organization_id = m.organization_id AND a.medicine_id = m.id) AS alternatives
        FROM catalog.medicines m
        JOIN catalog.medicine_prices p ON p.organization_id = m.organization_id AND p.medicine_id = m.id
        JOIN catalog.medicine_categories c ON c.id = m.category_id
        JOIN catalog.dosage_forms f ON f.id = m.dosage_form_id
        JOIN catalog.tax_categories t ON t.id = m.tax_category_id
        LEFT JOIN catalog.manufacturers mf ON mf.id = m.manufacturer_id
        WHERE m.organization_id = @o AND m.id = ANY(@ids)
        """;

    /// <summary>The medicine, or null when it does not exist. <paramref name="forUpdate"/> locks it until the transaction ends.</summary>
    public static async Task<MedicineDetail?> FindAsync(DbSession s, Actor actor, Guid id, bool forUpdate = false)
    {
        if (forUpdate)
        {
            // The medicine is read after the lock was granted, so a waiting request sees the committed change.
            await s.ExecuteAsync("SELECT 1 FROM catalog.medicines WHERE organization_id = @o AND id = @id FOR UPDATE", ("o", actor.OrganizationId), ("id", id));
        }

        return (await FindManyAsync(s, actor, [id])).FirstOrDefault();
    }

    public static async Task<List<MedicineDetail>> FindManyAsync(DbSession s, Actor actor, Guid[] ids)
    {
        var ingredients = (await s.QueryAsync("""
            SELECT i.medicine_id, i.active_ingredient_id, a.name_en, a.name_ar, i.strength_value, i.strength_unit, i.sort_order
            FROM catalog.medicine_ingredients i JOIN catalog.active_ingredients a ON a.id = i.active_ingredient_id
            WHERE i.organization_id = @o AND i.medicine_id = ANY(@ids) ORDER BY i.sort_order, a.normalized_name_en
            """, r => (MedicineId: r.GetGuid(0), Item: new MedicineIngredient(r.GetGuid(1), r.GetString(2), r.Get<string>("name_ar"), r.GetDecimal(4), r.GetString(5), r.GetInt32(6))),
            ("o", actor.OrganizationId), ("ids", ids))).ToLookup(i => i.MedicineId, i => i.Item);

        var barcodes = (await s.QueryAsync("""
            SELECT medicine_id, id, code, normalized_code, format, source, is_primary FROM catalog.medicine_barcodes
            WHERE organization_id = @o AND medicine_id = ANY(@ids) ORDER BY is_primary DESC, created_at, id
            """, r => (MedicineId: r.GetGuid(0), Item: new MedicineBarcode(r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetBoolean(6))),
            ("o", actor.OrganizationId), ("ids", ids))).ToLookup(b => b.MedicineId, b => b.Item);

        var branchPrices = (await s.QueryAsync("""
            SELECT medicine_id, branch_id, pack_price, base_unit_price FROM catalog.branch_medicine_prices
            WHERE organization_id = @o AND medicine_id = ANY(@ids) AND branch_id = ANY(@branches) ORDER BY branch_id
            """, r => (MedicineId: r.GetGuid(0), Item: (BranchId: r.GetGuid(1), Price: new PackPrice(r.GetDecimal(2), r.Get<decimal?>("base_unit_price")))),
            ("o", actor.OrganizationId), ("ids", ids), ("branches", actor.Branches.Select(b => b.Id).ToArray()))).ToLookup(p => p.MedicineId, p => p.Item);

        var canSeeCost = actor.Can("catalog.costs.read");
        return await s.QueryAsync(Sql, r =>
        {
            var id = r.Get<Guid>("id");
            return Map(r, [.. ingredients[id]], [.. barcodes[id]], [.. branchPrices[id]], canSeeCost);
        }, ("o", actor.OrganizationId), ("ids", ids));
    }

    private static MedicineDetail Map(NpgsqlDataReader r, IReadOnlyList<MedicineIngredient> ingredients, IReadOnlyList<MedicineBarcode> barcodes,
        IReadOnlyList<(Guid BranchId, PackPrice Price)> branchPrices, bool canSeeCost)
    {
        var (packSize, split) = (r.Get<int>("pack_size"), r.Get<bool>("allow_split_pack"));
        var price = new PackPrice(r.Get<decimal>("pack_price"), r.Get<decimal?>("base_unit_price"));
        return new MedicineDetail
        {
            Id = r.Get<Guid>("id"),
            Code = r.Get<string>("code")!,
            TradeNameEn = r.Get<string>("trade_name_en")!,
            TradeNameAr = r.Get<string>("trade_name_ar"),
            GenericName = r.Get<string>("generic_name"),
            CategoryId = r.Get<Guid>("category_id"),
            Category = Name(r, "category")!,
            ManufacturerId = r.Get<Guid?>("manufacturer_id"),
            Manufacturer = Name(r, "manufacturer"),
            DosageFormId = r.Get<Guid>("dosage_form_id"),
            DosageForm = Name(r, "form")!,
            TaxCategoryId = r.Get<Guid>("tax_category_id"),
            TaxCategory = Name(r, "tax")!,
            TaxRatePercent = r.Get<decimal>("rate_percent"),
            StrengthText = r.Get<string>("strength_text"),
            Ingredients = ingredients,
            Barcodes = barcodes,
            AlternativesCount = r.Get<int>("alternatives"),
            PackSize = packSize,
            BaseUnitNameEn = r.Get<string>("base_unit_name_en")!,
            BaseUnitNameAr = r.Get<string>("base_unit_name_ar"),
            AllowSplitPack = split,
            PackDescription = r.Get<string>("pack_description"),
            DescriptionEn = r.Get<string>("description_en"),
            DescriptionAr = r.Get<string>("description_ar"),
            PrescriptionClass = r.Get<string>("prescription_class")!,
            DefaultMinStock = r.Get<int?>("default_min_stock"),
            StorageCondition = r.Get<string>("storage_condition")!,
            IsRefrigerated = r.Get<string>("storage_condition") == StorageCondition.Refrigerated,
            ProtectFromLight = r.Get<bool>("protect_from_light"),
            StorageInstructionsEn = r.Get<string>("storage_instructions_en"),
            StorageInstructionsAr = r.Get<string>("storage_instructions_ar"),
            Price = new MedicinePrice(price.Pack, price.BaseUnit, price.UnitPrice(packSize, split)),
            BranchPrices = [.. branchPrices.Select(b => new BranchPrice(b.BranchId, b.Price.Pack, b.Price.BaseUnit, b.Price.UnitPrice(packSize, split)))],
            LastPurchaseCost = canSeeCost ? r.Get<decimal?>("last_purchase_cost") : null,
            LastPurchaseCostAt = canSeeCost ? r.Get<DateTimeOffset?>("last_purchase_cost_at") : null,
            Status = r.Get<string>("status")!,
            DeactivatedAt = r.Get<DateTimeOffset?>("deactivated_at"),
            DeactivationReason = r.Get<string>("deactivation_reason"),
            CreatedAt = r.Get<DateTimeOffset>("created_at"),
            UpdatedAt = r.Get<DateTimeOffset?>("updated_at"),
            Etag = r.ETag(),
        };
    }

    internal static LocalizedName? Name(NpgsqlDataReader r, string prefix)
        => r.Get<string>(prefix + "_en") is { } en ? new LocalizedName(en, r.Get<string>(prefix + "_ar")) : null;
}
