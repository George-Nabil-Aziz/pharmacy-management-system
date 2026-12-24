using System.Data.Common;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure;

/// <summary>Used until Inventory registers its own probe (the last registration wins).</summary>
internal sealed class NoStockProbe : IMedicineStockProbe
{
    public Task<MedicineStock> GetStockAsync(DbTransaction transaction, Guid organizationId, Guid medicineId, CancellationToken cancellationToken)
        => Task.FromResult(new MedicineStock(0, 0));
}
