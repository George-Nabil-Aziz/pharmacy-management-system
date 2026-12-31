namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>A medicine for which the branch has its own reorder levels, and what it can sell of it now. All in base units.</summary>
/// <param name="Sellable">Not expired, not in quarantine, not reserved and outside the do-not-sell window.</param>
/// <param name="LowSince">Since when the low-stock job knows that it is below the minimum; null when it is not.</param>
public sealed record ReorderStock(Guid MedicineId, int Min, int Max, long Sellable, DateTimeOffset? LowSince);

/// <summary>What purchasing needs to suggest orders (FR-05-052).</summary>
public interface IReorderStock
{
    /// <summary>
    /// The active reorder levels of a branch. Inactive medicines are left out, and so are medicines with only a default minimum in
    /// the catalog, because without a maximum there is no quantity to suggest. Reads on its own connection.
    /// </summary>
    Task<IReadOnlyList<ReorderStock>> GetAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken);
}
