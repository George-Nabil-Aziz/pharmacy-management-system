using System.Data.Common;

namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>
/// Implemented by Catalog, which comes after Organization: <c>DefaultTaxCategoryId</c> must be an active tax category
/// (US-02-07-AC4). Until Catalog registers it, every category id is refused.
/// </summary>
public interface ITaxCategoryCheck
{
    Task<bool> IsActiveAsync(DbTransaction transaction, Guid organizationId, Guid taxCategoryId, CancellationToken cancellationToken);
}
