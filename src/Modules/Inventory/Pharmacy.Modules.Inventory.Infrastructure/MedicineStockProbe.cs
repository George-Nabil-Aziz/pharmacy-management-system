using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.Modules.Inventory.Infrastructure;

/// <summary>
/// Tells the catalog whether a medicine is in stock. The catalog holds its lock on the medicine; operations that add stock
/// lock the medicine first (<see cref="IMedicineLocks"/>), so they finish before this reads or start after the change.
/// </summary>
public sealed class MedicineStockProbe : IMedicineStockProbe
{
    public async Task<MedicineStock> GetStockAsync(DbTransaction transaction, Guid organizationId, Guid medicineId, CancellationToken cancellationToken)
        => (await DbSession.Join(transaction, cancellationToken).FirstAsync(
            "SELECT COALESCE(sum(on_hand), 0), COALESCE(sum(reserved), 0) FROM inventory.batch_balances WHERE organization_id = @o AND medicine_id = @m",
            r => new MedicineStock(r.GetInt64(0), r.GetInt64(1)), ("o", organizationId), ("m", medicineId)))!;
}
