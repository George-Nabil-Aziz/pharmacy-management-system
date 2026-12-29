using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="Expired">Cost of the stock that has expired.</param>
/// <param name="NearExpiry">Cost of the stock that expires within the window of the branch.</param>
public sealed record ExpiryValues(decimal Expired, decimal NearExpiry);

/// <summary>Stock that has expired or expires soon. The report, the dashboard and the comparison of the branches use the same batches.</summary>
public sealed class ExpiringStock(IStockOnHand stock, ISettingsReader settings)
{
    /// <param name="days">Null: the near-expiry threshold of the branch.</param>
    public async Task<IReadOnlyList<BatchOnHand>> GetAsync(Guid organizationId, Guid branchId, DateOnly today, int? days, CancellationToken ct)
    {
        var until = today.AddDays(days ?? await settings.GetAsync(PharmacySettings.NearExpiryThresholdDays, organizationId, branchId, ct));
        return [.. (await stock.GetAsync(organizationId, branchId, ct)).Where(b => b.ExpiryDate <= until)];
    }

    public async Task<ExpiryValues> ValuesAsync(Guid organizationId, Guid branchId, DateOnly today, CancellationToken ct)
    {
        var batches = await GetAsync(organizationId, branchId, today, null, ct);
        return new ExpiryValues(batches.Where(b => b.ExpiryDate <= today).Sum(b => b.Value) + 0.00m, batches.Where(b => b.ExpiryDate > today).Sum(b => b.Value) + 0.00m);
    }
}
