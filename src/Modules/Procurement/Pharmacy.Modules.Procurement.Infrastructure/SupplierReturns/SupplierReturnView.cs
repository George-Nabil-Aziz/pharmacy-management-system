using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Procurement.Infrastructure.Receipts;

namespace Pharmacy.Modules.Procurement.Infrastructure.SupplierReturns;

public sealed record SupplierReturnMedicine(Guid Id, string Code, string TradeNameEn, string? TradeNameAr, string? StrengthText, string BaseUnitNameEn, string? BaseUnitNameAr, int PackSize, bool IsControlled)
{
    internal static SupplierReturnMedicine Of(CatalogMedicine m)
        => new(m.Id, m.Code, m.TradeNameEn, m.TradeNameAr, m.StrengthText, m.BaseUnitNameEn, m.BaseUnitNameAr, m.PackSize, m.IsControlled);
}

/// <summary>What goes back of one batch.</summary>
/// <param name="Quantity">Base units.</param>
/// <param name="SelectionMode"><c>Fefo</c>, or <c>Manual</c> when the user picked the batch.</param>
public sealed record SupplierReturnLineView(
    Guid Id, SupplierReturnMedicine Medicine, Guid BatchId, string BatchNumber, DateOnly ExpiryDate, int Quantity, decimal UnitCost, decimal LineValue, string SelectionMode)
{
    internal const string Select = "SELECT * FROM procurement.supplier_return_lines WHERE organization_id = @o AND supplier_return_id = @id ORDER BY line_no";

    internal static SupplierReturnLineView Map(NpgsqlDataReader r, IReadOnlyDictionary<Guid, CatalogMedicine> medicines, IReadOnlyDictionary<Guid, BatchLabel> labels)
    {
        var batchId = r.Get<Guid>("batch_id");
        return new(r.Get<Guid>("id"), SupplierReturnMedicine.Of(medicines[r.Get<Guid>("medicine_id")]), batchId, labels[batchId].BatchNumber, labels[batchId].ExpiryDate, r.Get<int>("quantity"),
            r.Get<decimal>("unit_cost"), r.Get<decimal>("line_value"), r.Get<string>("selection_mode")!);
    }
}

/// <summary>A return to a supplier with its lines. <see cref="Etag"/> is part of the body because the answer to a posting is stored and replayed.</summary>
/// <param name="EditedBy">Everybody who saved the draft after it was created.</param>
/// <param name="NeedsAnotherPerson">The user who asks wrote a part of this draft and may not post it, because it contains a medicine that is controlled now.</param>
public sealed record SupplierReturnView(
    Guid Id, string Status, string? Number, ReceiptSupplier Supplier, string ReasonCode, string? Notes, decimal TotalValue, DateOnly? BusinessDate, DateTimeOffset? PostedAt, Guid? PostedBy,
    DateTimeOffset CreatedAt, Guid CreatedBy, IReadOnlyList<Guid> EditedBy, DateTimeOffset UpdatedAt, bool NeedsAnotherPerson, string Etag,
    IReadOnlyList<SupplierReturnLineView> Lines)
{
    internal const string Select = $"""
        SELECT r.*, r.xmin::text AS etag, {ReceiptSupplier.Columns}
        FROM procurement.supplier_returns r JOIN procurement.suppliers s ON s.organization_id = r.organization_id AND s.id = r.supplier_id
        WHERE r.organization_id = @o AND r.branch_id = @b AND r.id = @id
        """;

    internal static SupplierReturnView Map(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<string>("number"), ReceiptSupplier.Map(r), r.Get<string>("reason_code")!, r.Get<string>("notes"), r.Get<decimal>("total_value"),
        r.Get<DateOnly?>("business_date"), r.Get<DateTimeOffset?>("posted_at"), r.Get<Guid?>("posted_by"), r.Get<DateTimeOffset>("created_at"), r.Get<Guid>("created_by"), r.Get<Guid[]>("edited_by")!,
        r.Get<DateTimeOffset>("updated_at"), false, r.ETag(), []);
}
