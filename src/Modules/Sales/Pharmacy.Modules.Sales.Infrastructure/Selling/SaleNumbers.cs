using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>Invoice numbers for the stock card.</summary>
public sealed class SaleNumbers(Db db) : IStockDocumentNumbers
{
    public async Task<IReadOnlyDictionary<Guid, string>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> documentIds, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.QueryAsync("SELECT id, invoice_number FROM sales.sales WHERE organization_id = @o AND id = ANY(@ids)", r => (Id: r.GetGuid(0), Number: r.GetString(1)),
            ("o", organizationId), ("ids", documentIds.ToArray()))).ToDictionary(d => d.Id, d => d.Number);
    }
}
