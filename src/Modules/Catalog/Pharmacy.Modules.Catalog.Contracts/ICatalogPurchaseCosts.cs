using System.Data.Common;

namespace Pharmacy.Modules.Catalog.Contracts;

/// <summary>Keeps the last purchase cost of medicines, which is for information only (BR-03-016).</summary>
public interface ICatalogPurchaseCosts
{
    /// <summary>
    /// Records the unit costs of a posted goods receipt in the caller's transaction. A receipt posted earlier than the
    /// recorded one changes nothing, so repeated or late calls are harmless (FR-03-042).
    /// </summary>
    /// <param name="costPerBaseUnit">Cost of one base unit for each medicine id.</param>
    Task RecordAsync(DbTransaction transaction, Guid organizationId, DateTimeOffset postedAt, IReadOnlyDictionary<Guid, decimal> costPerBaseUnit, CancellationToken cancellationToken);
}
