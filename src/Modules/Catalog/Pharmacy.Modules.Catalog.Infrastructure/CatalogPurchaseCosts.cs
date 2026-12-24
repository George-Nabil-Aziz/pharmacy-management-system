using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure;

public sealed class CatalogPurchaseCosts : ICatalogPurchaseCosts
{
    public async Task RecordAsync(DbTransaction transaction, Guid organizationId, DateTimeOffset postedAt, IReadOnlyDictionary<Guid, decimal> costPerBaseUnit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(costPerBaseUnit);
        var s = DbSession.Join(transaction, cancellationToken);

        // In id order, so two receipts with the same medicines cannot block each other.
        foreach (var (medicineId, cost) in costPerBaseUnit.OrderBy(c => c.Key))
        {
            await s.ExecuteAsync("""
                UPDATE catalog.medicines SET last_purchase_cost = @cost, last_purchase_cost_at = @at
                WHERE organization_id = @o AND id = @m AND (last_purchase_cost_at IS NULL OR last_purchase_cost_at < @at)
                """, ("cost", cost), ("at", postedAt.ToUniversalTime()), ("o", organizationId), ("m", medicineId));
        }
    }
}
