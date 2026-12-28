using System.Data.Common;

namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>Stock that arrives with a goods receipt. The batch is found by medicine, number, expiry, cost and supplier, or created (BR-04-004).</summary>
/// <param name="LineId">Line of the document; stored on the movement.</param>
/// <param name="PackSize">The pack size that <paramref name="Quantity"/> and <paramref name="UnitCost"/> were calculated with. The posting is refused when it has changed since.</param>
/// <param name="BatchNumber">As typed; it is normalized here.</param>
/// <param name="UnitCost">Cost of one base unit, at most 4 decimals.</param>
/// <param name="Quantity">Base units, bonus included.</param>
public sealed record InboundLine(Guid LineId, Guid MedicineId, int PackSize, string BatchNumber, DateOnly ExpiryDate, decimal UnitCost, int Quantity, Guid? SupplierId);

/// <param name="BatchIds">The batch of each line, in the order of the lines. Empty after a failure.</param>
public sealed record InboundResult(IReadOnlyList<Guid> BatchIds, StockFailure? Failure);

/// <summary>A quantity of one batch, in base units.</summary>
/// <param name="LineId">Line of the document; stored on the movement.</param>
public sealed record BatchQuantity(Guid BatchId, int Quantity, Guid LineId);

public enum StockIssue
{
    /// <summary>The batches come from <see cref="IInventoryAllocation.AllocateAsync"/> in the same transaction.</summary>
    Sale,

    /// <summary>Takes a posted receipt back from its batches; refused when part of it is already gone.</summary>
    ReceiptReversal,
}

public enum StockReturn
{
    /// <summary>Back into the batches of a voided sale, also when they have expired or are quarantined.</summary>
    SaleVoid,

    /// <summary>Back on the shelf: only into a batch that may still be sold (BR-04-032).</summary>
    SalesReturn,
}

/// <summary>
/// Changes stock for documents of other modules. Every method works in the caller's transaction and never commits.
/// <para>
/// Lock order (BR-04-007): idempotency record, own document rows, then <b>one</b> call of this module with all lines of the
/// document (an allocation and the sale posting of its batches count as one), then the document number as the last step. A
/// second call for other batches could deadlock with another document.
/// </para>
/// </summary>
public interface IInventoryLedger
{
    /// <summary>Uses its own connection, so call it before opening the transaction.</summary>
    Task<StockContext> PrepareAsync(Guid organizationId, Guid branchId, Guid userId, string correlationId, CancellationToken cancellationToken);

    /// <summary>Posts a goods receipt. A batch number in quarantine is refused with <c>INVENTORY.BATCH_QUARANTINED</c>; <c>batches</c> names all of them.</summary>
    Task<InboundResult> ReceiveAsync(DbTransaction transaction, StockContext context, Guid documentId, IReadOnlyList<InboundLine> lines, CancellationToken cancellationToken);

    /// <summary>Takes stock out of known batches. Null when it is done.</summary>
    Task<StockFailure?> IssueAsync(DbTransaction transaction, StockContext context, StockIssue type, Guid documentId, IReadOnlyList<BatchQuantity> lines, CancellationToken cancellationToken);

    /// <summary>Puts stock back into the batches it came from. Null when it is done.</summary>
    Task<StockFailure?> ReturnAsync(DbTransaction transaction, StockContext context, StockReturn type, Guid documentId, IReadOnlyList<BatchQuantity> lines, CancellationToken cancellationToken);

    /// <summary>
    /// Everything the branch has of each medicine, whatever the state of the batches, in base units. After a posting in the same
    /// transaction it contains that posting (US-08-15).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, int>> GetOnHandAsync(DbTransaction transaction, StockContext context, IReadOnlyCollection<Guid> medicineIds, CancellationToken cancellationToken);
}
