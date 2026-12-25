using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.Modules.Inventory.Infrastructure.Documents;

/// <summary>Types of stock documents; also the source document types of their movements.</summary>
public static class DocumentType
{
    public const string Adjustment = "StockAdjustment";
    public const string WriteOff = "WriteOff";
    public const string OpeningBalance = "OpeningBalance";
}

public static class DocumentStatus
{
    public const string Draft = "Draft";
    public const string PendingApproval = "PendingApproval";
    public const string Posted = "Posted";
    public const string Rejected = "Rejected";

    public static IReadOnlyList<string> All { get; } = [Draft, PendingApproval, Posted, Rejected];
}

/// <summary>A stock document. The lines are only in the answer to reading one document; an opening balance can have 5,000.</summary>
public sealed record StockDocumentView
{
    public required Guid Id { get; init; }
    public required string Type { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WriteOffType { get; init; }
    public string? Number { get; init; }
    public required string Status { get; init; }
    public string? Note { get; init; }
    public required int LineCount { get; init; }

    /// <summary>Only with <c>reports.inventory.read</c>; fixed when the document is submitted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? Value { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required Guid CreatedBy { get; init; }

    /// <summary>Everybody who changed the draft after it was created: they may not approve it.</summary>
    public required IReadOnlyList<Guid> EditedBy { get; init; }
    public DateTimeOffset? SubmittedAt { get; init; }
    public Guid? SubmittedBy { get; init; }
    public DateTimeOffset? ApprovedAt { get; init; }
    public Guid? ApprovedBy { get; init; }
    public DateTimeOffset? RejectedAt { get; init; }
    public Guid? RejectedBy { get; init; }
    public string? RejectionReason { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StockDocumentLineView>? Lines { get; init; }
    public required string Etag { get; init; }

    internal const string Select = """
        SELECT d.*, d.xmin::text AS etag, (SELECT count(*)::integer FROM inventory.stock_document_lines l WHERE l.document_id = d.id) AS line_count
        FROM inventory.stock_documents d WHERE d.organization_id = @o AND d.branch_id = @b AND d.type = @type
        """;

    internal static StockDocumentView Map(NpgsqlDataReader r, bool withCosts) => new()
    {
        Id = r.Get<Guid>("id"),
        Type = r.Get<string>("type")!,
        WriteOffType = r.Get<string>("write_off_type"),
        Number = r.Get<string>("number"),
        Status = r.Get<string>("status")!,
        Note = r.Get<string>("note"),
        LineCount = r.Get<int>("line_count"),
        Value = withCosts ? r.Get<decimal>("value_amount") : null,
        CreatedAt = r.Get<DateTimeOffset>("created_at"),
        CreatedBy = r.Get<Guid>("created_by"),
        EditedBy = r.Get<Guid[]>("edited_by")!,
        SubmittedAt = r.Get<DateTimeOffset?>("submitted_at"),
        SubmittedBy = r.Get<Guid?>("submitted_by"),
        ApprovedAt = r.Get<DateTimeOffset?>("approved_at"),
        ApprovedBy = r.Get<Guid?>("approved_by"),
        RejectedAt = r.Get<DateTimeOffset?>("rejected_at"),
        RejectedBy = r.Get<Guid?>("rejected_by"),
        RejectionReason = r.Get<string>("rejection_reason"),
        Etag = r.ETag(),
    };
}

/// <summary>For a reclassification, the batch fields describe the batch that gets the stock.</summary>
public sealed record StockDocumentLineView(
    Guid Id, MedicineName Medicine, string Direction, Guid? BatchId, string BatchNumber, DateOnly ExpiryDate, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? UnitCost,
    decimal? SellingPriceOverride, int Quantity, string? ReasonCode, string? Note);

/// <summary>A line as it is stored.</summary>
public sealed record DocumentLine
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required Guid MedicineId { get; init; }
    public required string Direction { get; init; }
    public Guid? BatchId { get; init; }
    public string? BatchNumber { get; init; }
    public DateOnly? ExpiryDate { get; init; }
    public decimal? UnitCost { get; init; }
    public decimal? SellingPriceOverride { get; init; }
    public required int PackSize { get; init; }
    public required int Quantity { get; init; }
    public string? ReasonCode { get; init; }
    public string? Note { get; init; }
}

public static class Direction
{
    public const string Increase = "Increase";
    public const string Decrease = "Decrease";

    /// <summary>Moves stock to a batch with the right number or expiry date (FR-04-038).</summary>
    public const string Reclassify = "Reclassify";
}
