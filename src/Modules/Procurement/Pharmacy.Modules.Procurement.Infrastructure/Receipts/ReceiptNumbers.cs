using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Receipts;

/// <summary>Numbers of goods receipts for the stock card.</summary>
public sealed class ReceiptNumbers(Db db) : IStockDocumentNumbers
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> documentIds, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("SELECT id, number FROM procurement.goods_receipts WHERE organization_id = @o AND id = ANY(@ids) AND number IS NOT NULL", r => (Id: r.GetGuid(0), Number: r.GetString(1)),
            ("o", organizationId), ("ids", documentIds.ToArray()))).ToDictionary(d => d.Id, d => d.Number);
    }
}
