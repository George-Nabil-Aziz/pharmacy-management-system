using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Documents;
using Pharmacy.Modules.Inventory.Infrastructure.Endpoints;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Inventory.Infrastructure.Stock;

namespace Pharmacy.Modules.Inventory.Infrastructure;

/// <summary>Registers the Inventory module: its services and its endpoints.</summary>
public static class InventoryModule
{
    public static IServiceCollection AddInventoryModule(this IServiceCollection services) => services
        .AddSingleton<IMedicineStockProbe, MedicineStockProbe>()
        .AddSingleton<StockContexts>()
        .AddSingleton<IInventoryLedger, InventoryLedger>()
        .AddSingleton<IInventoryAllocation, InventoryAllocation>()
        .AddSingleton<BatchQueries>()
        .AddSingleton<BatchCorrection>()
        .AddSingleton<StockOverview>()
        .AddSingleton<StockDocuments>()
        .AddSingleton<OpeningBalanceService>()
        .AddSingleton<OpeningBalanceImport>()
        .AddSingleton<CorrectionDrafts>()
        .AddSingleton<DocumentPosting>()
        .AddSingleton<DocumentWorkflow>()
        .AddSingleton<StockCard>();

    public static IEndpointRouteBuilder MapInventoryEndpoints(this IEndpointRouteBuilder app) => app
        .MapBatchEndpoints()
        .MapAllocationEndpoints()
        .MapStockEndpoints()
        .MapOpeningBalanceEndpoints()
        .MapCorrectionEndpoints();
}
