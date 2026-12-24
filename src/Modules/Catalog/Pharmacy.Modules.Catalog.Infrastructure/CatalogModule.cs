using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Catalog.Infrastructure.Endpoints;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;
using Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure;

/// <summary>Registers the Catalog module: its services and its endpoints.</summary>
public static class CatalogModule
{
    public static IServiceCollection AddCatalogModule(this IServiceCollection services) => services
        .AddSingleton<ReferenceDataService>()
        .AddSingleton<CategoryService>()
        .AddSingleton<TaxCategoryService>()
        .AddSingleton<IActiveIngredientQueries, ReferenceQueries>()
        .AddSingleton<ITaxCategoryCheck, ReferenceQueries>()
        .AddSingleton<IMedicineStockProbe, NoStockProbe>()
        .AddSingleton<MedicineService>()
        .AddSingleton<BarcodeService>()
        .AddSingleton<PriceService>()
        .AddSingleton<MedicineSearch>()
        .AddSingleton<MedicineList>()
        .AddSingleton<MedicineLifecycleService>()
        .AddSingleton<ICatalogQueries, CatalogQueries>()
        .AddSingleton<IMedicineLocks, MedicineLocks>()
        .AddSingleton<ICatalogPurchaseCosts, CatalogPurchaseCosts>();

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app) => app
        .MapReferenceDataEndpoints()
        .MapMedicineEndpoints()
        .MapBarcodeEndpoints()
        .MapPriceEndpoints();
}
