using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Catalog.Infrastructure.Endpoints;
using Pharmacy.Modules.Catalog.Infrastructure.Import;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;
using Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

namespace Pharmacy.Modules.Catalog.Infrastructure;

/// <summary>Registers the Catalog module: its services and its endpoints.</summary>
public static class CatalogModule
{
    public static IServiceCollection AddCatalogModule(this IServiceCollection services) => services
        .AddSingleton<ReferenceDataService>()
        .AddSingleton<CategoryService>()
        .AddSingleton<TaxCategoryService>()
        .AddSingleton<IActiveIngredientQueries, ReferenceQueries>()
        .AddSingleton<IMedicineStockProbe, NoStockProbe>()
        .AddSingleton<MedicineService>()
        .AddSingleton<BarcodeService>()
        .AddSingleton<PriceService>()
        .AddSingleton<MedicineAlternatives>()
        .AddSingleton<IMedicineAlternatives>(services => services.GetRequiredService<MedicineAlternatives>())
        .AddSingleton<MedicineImport>()
        .AddSingleton<IFileExportKind, MedicineFile>()
        .AddSingleton<MedicineExport>()
        .AddSingleton<ImportReports>()
        .AddSingleton<IBackgroundJob, ImportCleanupJob>()
        .AddSingleton<MedicineSearch>()
        .AddSingleton<ShelfLabels>()
        .AddSingleton<IMedicineSearch>(services => services.GetRequiredService<MedicineSearch>())
        .AddSingleton<MedicineList>()
        .AddSingleton<MedicineLifecycleService>()
        .AddSingleton<ICatalogQueries, CatalogQueries>()
        .AddSingleton<IMedicineLocks, MedicineLocks>()
        .AddSingleton<ICatalogPurchaseCosts, CatalogPurchaseCosts>();

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app) => app
        .MapReferenceDataEndpoints()
        .MapMedicineEndpoints()
        .MapBarcodeEndpoints()
        .MapPriceEndpoints()
        .MapAlternativeEndpoints()
        .MapImportEndpoints();
}
