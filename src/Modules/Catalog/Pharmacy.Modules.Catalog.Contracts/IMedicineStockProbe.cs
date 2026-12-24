using System.Data.Common;

namespace Pharmacy.Modules.Catalog.Contracts;

/// <summary>Stock of one medicine over all branches, in base units.</summary>
public sealed record MedicineStock(long OnHand, long Reserved);

/// <summary>
/// The stock facts the catalog needs before it changes a pack size or deactivates a medicine. Declared here and
/// implemented by Inventory, because Inventory depends on Catalog and not the reverse (SPEC-03 §8.1).
/// </summary>
/// <remarks>
/// Called while the medicine row is locked <c>FOR UPDATE</c>. Inserting a new batch of the medicine waits for that lock
/// through its foreign key; an operation that adds stock to an existing batch must lock the medicine row itself.
/// </remarks>
public interface IMedicineStockProbe
{
    Task<MedicineStock> GetStockAsync(DbTransaction transaction, Guid organizationId, Guid medicineId, CancellationToken cancellationToken);
}
