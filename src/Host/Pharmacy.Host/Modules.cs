using System.Reflection;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Infrastructure;
using Pharmacy.Modules.Finance.Infrastructure;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.Modules.Inventory.Infrastructure;
using Pharmacy.Modules.Organization.Infrastructure;
using Pharmacy.Modules.Patients.Infrastructure;
using Pharmacy.Modules.Platform.Infrastructure;
using Pharmacy.Modules.Prescriptions.Infrastructure;
using Pharmacy.Modules.Procurement.Infrastructure;
using Pharmacy.Modules.Sales.Infrastructure;
using Pharmacy.Modules.Identity.Infrastructure.Endpoints;

namespace Pharmacy.Host;

/// <summary>The modules of the application in dependency order (SYSTEM-ARCHITECTURE §4.2).</summary>
public static class Modules
{
    /// <summary>Assemblies with migrations, in the order they are applied: platform tables first, then each module after the ones it references.</summary>
    public static IReadOnlyList<Assembly> MigrationAssemblies { get; } =
    [
        typeof(SqlMigrator).Assembly,
        typeof(OrganizationModule).Assembly,
        typeof(IdentityModule).Assembly,
        typeof(CatalogModule).Assembly,
        typeof(InventoryModule).Assembly,
        typeof(ProcurementModule).Assembly,
        typeof(PatientsModule).Assembly,
        typeof(PrescriptionsModule).Assembly,
        typeof(SalesModule).Assembly,
        typeof(FinanceModule).Assembly,
        typeof(PlatformModule).Assembly,
    ];

    public static async Task MigrateAsync(string connectionString)
    {
        foreach (var assembly in MigrationAssemblies)
        {
            await SqlMigrator.ApplyAsync(connectionString, SqlMigrator.FromAssembly(assembly));
        }
    }

    public static IServiceCollection AddModules(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
        => services
            .AddOrganizationModule()
            .AddIdentityModule(configuration, environment)
            .AddCatalogModule()
            .AddInventoryModule()
            .AddProcurementModule()
            .AddPatientsModule()
            .AddPrescriptionsModule()
            .AddSalesModule()
            .AddFinanceModule()
            .AddPlatformModule();

    public static void MapModules(this IEndpointRouteBuilder app)
    {
        app.MapOrganizationEndpoints();
        app.MapIdentityEndpoints();
        app.MapCatalogEndpoints();
        app.MapInventoryEndpoints();
        app.MapProcurementEndpoints();
        app.MapPatientsEndpoints();
        app.MapPrescriptionsEndpoints();
        app.MapSalesEndpoints();
        app.MapFinanceEndpoints();
        app.MapPlatformEndpoints();
    }
}
