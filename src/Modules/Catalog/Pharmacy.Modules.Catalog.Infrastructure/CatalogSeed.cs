using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Catalog.Infrastructure;

public static class CatalogSeed
{
    /// <summary>Creates the dosage forms and the default tax category of a new organization, on the provisioning transaction (US-03-01-AC3).</summary>
    public static Task SeedAsync(DbSession s, Guid organizationId)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.ExecuteAsync("SELECT catalog.seed_organization(@o)", ("o", organizationId));
    }
}
