using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <summary>Return numbers for the stock card: a restocked item is a movement of its return.</summary>
public sealed class ReturnNumbers(Db db) : IStockDocumentNumbers
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> documentIds, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("SELECT id, return_number FROM sales.sales_returns WHERE organization_id = @o AND id = ANY(@ids) AND return_number IS NOT NULL", r => (Id: r.GetGuid(0), Number: r.GetString(1)),
            ("o", organizationId), ("ids", documentIds.ToArray()))).ToDictionary(d => d.Id, d => d.Number);
    }
}
