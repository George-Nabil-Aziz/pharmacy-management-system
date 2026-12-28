using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Prescriptions.Contracts;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Registration;

public sealed class PrescriptionItems(Db db) : IPrescriptionItems
{
    public async Task<IReadOnlyDictionary<Guid, Guid>> FindPrescriptionsAsync(Guid organizationId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
        {
            return new Dictionary<Guid, Guid>();
        }

        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("SELECT id, prescription_id FROM prescriptions.prescription_items WHERE organization_id = @o AND id = ANY (@ids)",
            r => (Item: r.GetGuid(0), Prescription: r.GetGuid(1)), ("o", organizationId), ("ids", itemIds.ToArray()))).ToDictionary(i => i.Item, i => i.Prescription);
    }
}
