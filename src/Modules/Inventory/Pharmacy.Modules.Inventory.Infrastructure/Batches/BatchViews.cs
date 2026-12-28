using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Infrastructure.Batches;

public sealed record MedicineName(Guid Id, string Code, string TradeNameEn, string? TradeNameAr, string? StrengthText, int PackSize)
{
    public static MedicineName Of(CatalogMedicine m) => new(m.Id, m.Code, m.TradeNameEn, m.TradeNameAr, m.StrengthText, m.PackSize);
}

/// <summary>A batch with its balance. Costs are null, and missing from the response, without <c>reports.inventory.read</c> (FR-04-030).</summary>
public sealed record BatchView
{
    public required Guid Id { get; init; }
    public required MedicineName Medicine { get; init; }
    public required string BatchNumber { get; init; }
    public required DateOnly ExpiryDate { get; init; }
    public Guid? SupplierId { get; init; }
    public decimal? SellingPriceOverride { get; init; }

    /// <summary>As stored by the last posting or the nightly job. <see cref="SaleEligible"/> is always up to date.</summary>
    public required string Status { get; init; }
    public required int OnHand { get; init; }
    public required int Reserved { get; init; }
    public required int Sellable { get; init; }
    public required bool SaleEligible { get; init; }

    /// <summary><c>Quarantined</c>, <c>Expired</c> or <c>DoNotSellWindow</c>; null for a batch that may be sold when it has stock.</summary>
    public string? IneligibleReason { get; init; }
    public string? QuarantineReason { get; init; }
    public DateTimeOffset? QuarantinedAt { get; init; }
    public Guid? QuarantinedBy { get; init; }
    public string? RecallReference { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? UnitCost { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? OnHandValue { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<MovementView>? Movements { get; init; }

    /// <summary>Which documents hold the reserved stock.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<BatchReservation>? Reservations { get; init; }

    public required string Etag { get; init; }

    internal const string Columns = """
        b.id, b.medicine_id, b.batch_number, b.expiry_date, b.unit_cost, b.supplier_id, b.selling_price_override, b.quarantined_at, b.quarantined_by, b.quarantine_reason, b.recall_reference, b.status, b.created_at, b.xmin::text AS etag,
        l.on_hand, l.reserved
        """;

    internal static BatchView Map(NpgsqlDataReader r, StockContext context, bool withCosts, Func<Guid, MedicineName> medicine)
    {
        var facts = new BatchFacts(r.Get<Guid>("id"), r.Get<Guid>("medicine_id"), r.Get<string>("batch_number")!, r.Get<DateOnly>("expiry_date"), r.Get<decimal>("unit_cost"),
            r.Get<decimal?>("selling_price_override"), r.Get<DateTimeOffset?>("quarantined_at") is not null, r.Get<DateTimeOffset>("created_at"));
        var stock = new BatchStock(facts, r.Get<int>("on_hand"), r.Get<int>("reserved"), 0);
        var reason = facts.IneligibleReason(context.BusinessDate, context.DoNotSellThrough);
        return new BatchView
        {
            Id = facts.Id,
            Medicine = medicine(facts.MedicineId),
            BatchNumber = facts.BatchNumber,
            ExpiryDate = facts.ExpiryDate,
            SupplierId = r.Get<Guid?>("supplier_id"),
            SellingPriceOverride = facts.SellingPriceOverride,
            Status = r.Get<string>("status")!,
            OnHand = stock.OnHand,
            Reserved = stock.Reserved,
            Sellable = reason is null ? stock.Available : 0,
            SaleEligible = reason is null && stock.Available > 0,
            IneligibleReason = reason,
            QuarantineReason = r.Get<string>("quarantine_reason"),
            QuarantinedAt = r.Get<DateTimeOffset?>("quarantined_at"),
            QuarantinedBy = r.Get<Guid?>("quarantined_by"),
            RecallReference = r.Get<string>("recall_reference"),
            CreatedAt = facts.CreatedAt,
            UnitCost = withCosts ? facts.UnitCost : null,
            OnHandValue = withCosts ? BuildingBlocks.Domain.Money.Of(stock.OnHand * facts.UnitCost).RoundToDocument().Amount : null,
            Etag = r.ETag(),
        };
    }
}

public sealed record BatchReservation(string DocumentType, Guid DocumentId, int Quantity);

/// <summary>One row of the ledger.</summary>
public sealed record MovementView(
    Guid Id, Guid BatchId, string BatchNumber, long BatchSequence, string Type, int QuantityDelta, int BalanceAfter, string SourceDocumentType, Guid SourceDocumentId, Guid? SourceLineId,
    DateTimeOffset OccurredAt, DateOnly BusinessDate, Guid UserId, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCost, [property: JsonIgnore] long Position)
{
    /// <summary>The printed number. <c>DocumentNumbers</c> adds it for documents of other modules.</summary>
    public string? SourceDocumentNumber { get; init; }

    internal const string Select = """
        SELECT m.*, b.batch_number, COALESCE((SELECT d.number FROM inventory.stock_documents d WHERE d.organization_id = m.organization_id AND d.id = m.source_document_id),
                (SELECT t.number FROM inventory.stocktakes t WHERE t.organization_id = m.organization_id AND t.id = m.source_document_id)) AS document_number
        FROM inventory.stock_movements m JOIN inventory.batches b ON b.id = m.batch_id
        WHERE m.organization_id = @o AND m.branch_id = @b
        """;

    internal static MovementView Map(NpgsqlDataReader r, bool withCosts) => new(
        r.Get<Guid>("id"), r.Get<Guid>("batch_id"), r.Get<string>("batch_number")!, r.Get<long>("batch_sequence"), r.Get<string>("type")!, r.Get<int>("quantity_delta"), r.Get<int>("balance_after"),
        r.Get<string>("source_document_type")!, r.Get<Guid>("source_document_id"), r.Get<Guid?>("source_line_id"), r.Get<DateTimeOffset>("occurred_at"), r.Get<DateOnly>("business_date"),
        r.Get<Guid>("user_id"), withCosts ? r.Get<decimal>("unit_cost") : null, r.Get<long>("position"))
    {
        SourceDocumentNumber = r.Get<string>("document_number"),
    };
}
