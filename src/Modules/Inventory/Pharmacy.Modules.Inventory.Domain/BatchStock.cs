using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Inventory.Domain;

/// <summary>Stored, derived status of a batch (BR-04-002). For display and filters: no decision may rely on it, because a batch expires at midnight before the nightly job runs.</summary>
public static class BatchStatus
{
    public const string Quarantined = "Quarantined";
    public const string Expired = "Expired";
    public const string Depleted = "Depleted";
    public const string Active = "Active";

    public static IReadOnlyList<string> All { get; } = [Active, Depleted, Expired, Quarantined];

    public static string Derive(bool quarantined, DateOnly expiryDate, int onHand, DateOnly businessDate)
        => quarantined ? Quarantined : expiryDate <= businessDate ? Expired : onHand == 0 ? Depleted : Active;
}

/// <summary>What does not change while stock moves.</summary>
public sealed record BatchFacts(
    Guid Id, Guid MedicineId, string BatchNumber, DateOnly ExpiryDate, decimal UnitCost, decimal? SellingPriceOverride, bool IsQuarantined, DateTimeOffset CreatedAt)
{
    /// <summary>Why the batch may not be sold, or null (BR-04-001). <paramref name="doNotSellThrough"/> is the business date plus the do-not-sell window.</summary>
    public string? IneligibleReason(DateOnly businessDate, DateOnly doNotSellThrough)
        => IsQuarantined ? "Quarantined" : ExpiryDate <= businessDate ? "Expired" : ExpiryDate <= doNotSellThrough ? "DoNotSellWindow" : null;
}

/// <summary>One movement of the ledger: the signed change, the balance after it and its number within the batch.</summary>
public sealed record LedgerEntry(int QuantityDelta, int BalanceAfter, long BatchSequence);

/// <summary>The balance of a batch, read under its row lock and changed by movements (INV-1 … INV-4).</summary>
public sealed class BatchStock(BatchFacts facts, int onHand, int reserved, long lastSequence)
{
    /// <summary>VR-04-001.</summary>
    public const int MaxQuantity = 1_000_000;

    public BatchFacts Facts { get; } = facts;

    public int OnHand { get; private set; } = onHand;

    public int Reserved { get; private set; } = reserved;

    /// <summary>The reservation in the database, to write only what changed.</summary>
    public int ReadReserved { get; } = reserved;

    public long LastSequence { get; private set; } = lastSequence;

    /// <summary>The sequence in the database, to prove that nobody changed the balance since it was read.</summary>
    public long ReadSequence { get; } = lastSequence;

    public int Available => OnHand - Reserved;

    /// <summary>Holds stock for a document: it can no longer leave in another way. No movement, because nothing moves.</summary>
    public void Reserve(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quantity, Available);
        Reserved += quantity;
    }

    public void Release(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quantity, Reserved);
        Reserved -= quantity;
    }

    /// <summary>Applies one movement. A refused movement changes nothing.</summary>
    public Result<LedgerEntry> Apply(MovementType type, int quantity)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        var delta = type.Sign * quantity;
        if (-delta > Available)
        {
            return Result<LedgerEntry>.Failure(-delta > OnHand
                ? InventoryErrors.InsufficientStock([new { batchId = Facts.Id, medicineId = Facts.MedicineId, requested = quantity, sellable = Available }])
                : InventoryErrors.ReservationConflict);
        }

        if ((long)OnHand + delta > int.MaxValue)
        {
            return Result<LedgerEntry>.Failure(InventoryErrors.BalanceTooLarge);
        }

        OnHand += delta;
        return Result<LedgerEntry>.Success(new LedgerEntry(delta, OnHand, ++LastSequence));
    }
}
