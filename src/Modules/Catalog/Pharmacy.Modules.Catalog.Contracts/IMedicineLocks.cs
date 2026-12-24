using System.Data.Common;

namespace Pharmacy.Modules.Catalog.Contracts;

/// <summary>The facts an operation that adds stock depends on. They stay as they are until its transaction ends.</summary>
public sealed record LockedMedicine(bool IsActive, int PackSize);

/// <summary>
/// Locks medicines for an operation that adds stock, before it reads or locks any balance. The lock makes it wait for a
/// running change of the pack size or status (which checks the stock under its own lock, see <see cref="IMedicineStockProbe"/>)
/// and for other operations that add stock of the same medicine. Sales do not take it and are not delayed by it.
/// </summary>
public interface IMedicineLocks
{
    /// <summary>Locks in id order. Unknown ids are missing from the result.</summary>
    Task<IReadOnlyDictionary<Guid, LockedMedicine>> LockAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> medicineIds, CancellationToken cancellationToken);
}
