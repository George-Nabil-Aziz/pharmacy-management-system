namespace Pharmacy.Modules.Catalog.Contracts;

/// <summary>The ranked medicine search of the catalog for other modules (US-03-11).</summary>
public interface IMedicineSearch
{
    /// <summary>
    /// Ids of the active medicines that match a name, ingredient, code or barcode, best match first. Read the details with
    /// <see cref="ICatalogQueries.GetMedicinesAsync"/>.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindActiveAsync(Guid organizationId, string query, int limit, CancellationToken cancellationToken);
}
