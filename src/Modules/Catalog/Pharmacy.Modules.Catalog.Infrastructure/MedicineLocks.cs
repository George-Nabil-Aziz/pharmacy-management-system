using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure;

public sealed class MedicineLocks : IMedicineLocks
{
    public async Task<IReadOnlyDictionary<Guid, LockedMedicine>> LockAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> medicineIds, CancellationToken cancellationToken)
        // Weaker than FOR UPDATE, so the foreign key checks of other inserts do not wait. The update of the last purchase
        // cost takes the same lock, so a receipt does not have to strengthen it later (two receipts would deadlock).
        => (await DbSession.Join(transaction, cancellationToken).QueryAsync("""
            SELECT id, status = 'Active', pack_size FROM catalog.medicines
            WHERE organization_id = @o AND id = ANY(@ids) ORDER BY id FOR NO KEY UPDATE
            """, r => (Id: r.GetGuid(0), Medicine: new LockedMedicine(r.GetBoolean(1), r.GetInt32(2))),
            ("o", organizationId), ("ids", medicineIds.Distinct().ToArray()))).ToDictionary(m => m.Id, m => m.Medicine);
}
