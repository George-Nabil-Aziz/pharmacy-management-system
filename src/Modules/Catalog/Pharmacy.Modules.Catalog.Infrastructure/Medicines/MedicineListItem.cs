using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Medicines;

/// <summary>One row of the medicine list and of the search result.</summary>
public sealed record MedicineListItem(
    Guid Id, string Code, string TradeNameEn, string? TradeNameAr, string? GenericName, string? StrengthText,
    LocalizedName Category, LocalizedName DosageForm, LocalizedName? Manufacturer, string PrescriptionClass, bool IsRefrigerated, int PackSize, bool AllowSplitPack,
    string BaseUnitNameEn, string? BaseUnitNameAr, string? PrimaryBarcode, string Status, MedicinePrice Price)
{
    /// <summary>Select list and joins; <c>@b</c> is the branch whose prices apply, or null.</summary>
    internal const string Columns = $"""
        m.id, m.code, m.trade_name_en, m.trade_name_ar, m.generic_name, m.strength_text, m.prescription_class, m.storage_condition, m.pack_size, m.allow_split_pack,
        m.base_unit_name_en, m.base_unit_name_ar, m.status, c.name_en AS category_en, c.name_ar AS category_ar, f.name_en AS form_en, f.name_ar AS form_ar,
        mf.name_en AS manufacturer_en, mf.name_ar AS manufacturer_ar, {CatalogQueries.PriceColumns},
        (SELECT code FROM catalog.medicine_barcodes b WHERE b.organization_id = m.organization_id AND b.medicine_id = m.id AND b.is_primary) AS barcode
        """;

    internal const string Joins = $"""
        JOIN catalog.medicine_categories c ON c.id = m.category_id
        JOIN catalog.dosage_forms f ON f.id = m.dosage_form_id
        LEFT JOIN catalog.manufacturers mf ON mf.id = m.manufacturer_id
        {CatalogQueries.PriceJoins}
        """;

    internal static MedicineListItem Map(NpgsqlDataReader r)
    {
        var (packSize, split) = (r.Get<int>("pack_size"), r.Get<bool>("allow_split_pack"));
        var price = new PackPrice(r.Get<decimal>("pack_price"), r.Get<decimal?>("base_unit_price"));
        return new MedicineListItem(r.Get<Guid>("id"), r.Get<string>("code")!, r.Get<string>("trade_name_en")!, r.Get<string>("trade_name_ar"), r.Get<string>("generic_name"), r.Get<string>("strength_text"),
            MedicineReader.Name(r, "category")!, MedicineReader.Name(r, "form")!, MedicineReader.Name(r, "manufacturer"), r.Get<string>("prescription_class")!,
            r.Get<string>("storage_condition") == StorageCondition.Refrigerated, packSize, split, r.Get<string>("base_unit_name_en")!, r.Get<string>("base_unit_name_ar"),
            r.Get<string>("barcode"), r.Get<string>("status")!, new MedicinePrice(price.Pack, price.BaseUnit, price.UnitPrice(packSize, split)));
    }
}
