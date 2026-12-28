using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.Modules.Inventory.Infrastructure.Stocktakes;

/// <summary>What the count changes. Only for approvers.</summary>
/// <param name="Lines">Lines with a difference.</param>
/// <param name="Surplus">Value of what is there and not in the system.</param>
/// <param name="Shortage">Value of what is missing, negative.</param>
/// <param name="WithoutCost">Found lines whose cost is unknown; the approval needs it.</param>
public sealed record StocktakeTotals(int Lines, decimal Surplus, decimal Shortage, int WithoutCost);

public sealed record StocktakeView
{
    public required Guid Id { get; init; }
    public required string Type { get; init; }
    public string? Number { get; init; }
    public required string Status { get; init; }
    public string? Note { get; init; }

    /// <summary>1 for the first count, one more after each return for a recount.</summary>
    public required int Round { get; init; }
    public string? RecountReason { get; init; }
    public required int LineCount { get; init; }

    /// <summary>Lines that are neither counted nor excluded.</summary>
    public required int OpenCount { get; init; }
    public required int ExcludedCount { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required Guid CreatedBy { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public Guid? StartedBy { get; init; }
    public DateTimeOffset? SubmittedAt { get; init; }
    public Guid? SubmittedBy { get; init; }
    public DateTimeOffset? ApprovedAt { get; init; }
    public Guid? ApprovedBy { get; init; }
    public DateTimeOffset? CancelledAt { get; init; }
    public Guid? CancelledBy { get; init; }
    public string? CancelReason { get; init; }

    /// <summary>This user counted or submitted and may not approve (BR-G-28).</summary>
    public required bool NeedsAnotherPerson { get; init; }

    /// <summary>The scope of a cycle count; only in the answer for one stocktake.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<MedicineName>? Medicines { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<Guid>? CategoryIds { get; init; }

    /// <summary>Missing without <c>inventory.stocktakes.approve</c>, and while nothing is counted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StocktakeTotals? Totals { get; init; }
    public required string Etag { get; init; }

    internal const string Select = """
        SELECT s.*, s.xmin::text AS etag, n.lines, n.open, n.excluded, COALESCE(s.submitted_by = @u, false) OR n.counted_by_me AS needs_another
        FROM inventory.stocktakes s CROSS JOIN LATERAL (
            SELECT count(*)::integer AS lines, (count(*) FILTER (WHERE counted_quantity IS NULL AND exclude_reason IS NULL))::integer AS open, (count(*) FILTER (WHERE exclude_reason IS NOT NULL))::integer AS excluded,
                COALESCE(bool_or(@u = ANY(edited_by)), false) AS counted_by_me
            FROM inventory.stocktake_lines WHERE stocktake_id = s.id) n
        WHERE s.organization_id = @o AND s.branch_id = @b
        """;

    internal static StocktakeView Map(NpgsqlDataReader r) => new()
    {
        Id = r.Get<Guid>("id"),
        Type = r.Get<string>("type")!,
        Number = r.Get<string>("number"),
        Status = r.Get<string>("status")!,
        Note = r.Get<string>("note"),
        Round = r.Get<int>("round"),
        RecountReason = r.Get<string>("recount_reason"),
        LineCount = r.Get<int>("lines"),
        OpenCount = r.Get<int>("open"),
        ExcludedCount = r.Get<int>("excluded"),
        CreatedAt = r.Get<DateTimeOffset>("created_at"),
        CreatedBy = r.Get<Guid>("created_by"),
        StartedAt = r.Get<DateTimeOffset?>("started_at"),
        StartedBy = r.Get<Guid?>("started_by"),
        SubmittedAt = r.Get<DateTimeOffset?>("submitted_at"),
        SubmittedBy = r.Get<Guid?>("submitted_by"),
        ApprovedAt = r.Get<DateTimeOffset?>("approved_at"),
        ApprovedBy = r.Get<Guid?>("approved_by"),
        CancelledAt = r.Get<DateTimeOffset?>("cancelled_at"),
        CancelledBy = r.Get<Guid?>("cancelled_by"),
        CancelReason = r.Get<string>("cancel_reason"),
        NeedsAnotherPerson = r.Get<bool>("needs_another"),
        Etag = r.ETag(),
    };
}

/// <summary>
/// One batch to count. What the system knows about its quantity is missing for everybody without <c>inventory.stocktakes.approve</c>:
/// who knows the expected number does not count (BR-04-024). Quantities are base units.
/// </summary>
public sealed record StocktakeLineView
{
    public required Guid Id { get; init; }
    public required MedicineName Medicine { get; init; }
    public required string BatchNumber { get; init; }
    public required DateOnly ExpiryDate { get; init; }

    /// <summary>A counter added it.</summary>
    public required bool IsFound { get; init; }

    /// <summary>Another line has the same number and date (the same goods at another cost), so the packs are shared between them.</summary>
    public required bool SharesLabel { get; init; }

    /// <summary>Whether the count can be changed now.</summary>
    public required bool IsOpen { get; init; }

    /// <summary>The approver wants it counted again.</summary>
    public required bool IsReturned { get; init; }
    public int? CountedQuantity { get; init; }
    public DateTimeOffset? CountedAt { get; init; }
    public Guid? CountedBy { get; init; }
    public string? ExcludeReason { get; init; }
    public string? ExcludeNote { get; init; }

    /// <summary>Null for a batch that the system does not know.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? BatchId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SnapshotOnHand { get; init; }

    /// <summary>What should have been there when it was counted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Expected { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Variance { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? VarianceValue { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? UnitCost { get; init; }
}

/// <summary>The lines of the stocktake @id with their difference.</summary>
internal static class StocktakeLines
{
    /// <summary>
    /// BR-04-023: expected is the snapshot and every later movement up to the moment of the count. The sequence says what the
    /// snapshot already contains, and the time says what had left the shelf. After the approval the stored numbers are used.
    /// </summary>
    public const string Source = """
        SELECT l.*, COALESCE(b.batch_number, l.batch_number) AS number, COALESCE(b.expiry_date, l.expiry_date) AS expiry, COALESCE(b.unit_cost, l.unit_cost) AS cost,
            COALESCE(l.expected, c.expected) AS due, COALESCE(l.variance, l.counted_quantity - c.expected) AS difference,
            COALESCE(l.variance_value, round((l.counted_quantity - c.expected) * COALESCE(b.unit_cost, l.unit_cost), 2)) AS difference_value
        FROM inventory.stocktake_lines l LEFT JOIN inventory.batches b ON b.id = l.batch_id
        LEFT JOIN LATERAL (
            SELECT (l.snapshot_on_hand + COALESCE(sum(m.quantity_delta), 0))::integer AS expected FROM inventory.stock_movements m
            WHERE m.batch_id = l.batch_id AND m.batch_sequence > l.snapshot_sequence AND m.occurred_at <= l.counted_at) c ON l.counted_quantity IS NOT NULL
        WHERE l.organization_id = @o AND l.stocktake_id = @id
        """;
}
