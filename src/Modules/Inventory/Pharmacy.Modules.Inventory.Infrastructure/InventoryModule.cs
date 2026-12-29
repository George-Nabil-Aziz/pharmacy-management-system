using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;
using Pharmacy.Modules.Inventory.Infrastructure.Documents;
using Pharmacy.Modules.Inventory.Infrastructure.Endpoints;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Inventory.Infrastructure.Reconciling;
using Pharmacy.Modules.Inventory.Infrastructure.Reordering;
using Pharmacy.Modules.Inventory.Infrastructure.Stock;
using Pharmacy.Modules.Inventory.Infrastructure.Stocktakes;

namespace Pharmacy.Modules.Inventory.Infrastructure;

/// <summary>Registers the Inventory module: its services and its endpoints.</summary>
public static class InventoryModule
{
    public static IServiceCollection AddInventoryModule(this IServiceCollection services) => services
        .AddSingleton<IMedicineStockProbe, MedicineStockProbe>()
        .AddSingleton<StockContexts>()
        .AddSingleton<StockBranches>()
        .AddSingleton<IInventoryLedger, InventoryLedger>()
        .AddSingleton<IInventoryAllocation, InventoryAllocation>()
        .AddSingleton<ISupplierReturnStock, SupplierReturnStock>()
        .AddSingleton<DocumentNumbers>()
        .AddSingleton<BatchQueries>()
        .AddSingleton<BatchCorrection>()
        .AddSingleton<BatchQuarantine>()
        .AddSingleton<IBackgroundJob, ExpiryJob>()
        .AddSingleton<ReorderLevels>()
        .AddSingleton<ReorderSettings>()
        .AddSingleton<IReorderStock, ReorderStockReader>()
        .AddSingleton<IBackgroundJob, LowStockJob>()
        .AddSingleton<Reconciliation>()
        .AddSingleton<Valuation>()
        .AddSingleton<IInventoryValuation>(services => services.GetRequiredService<Valuation>())
        .AddSingleton<IStockOnHand, StockOnHandReader>()
        .AddSingleton<IStockHistory, StockHistory>()
        .AddSingleton<IBackgroundJob, NightlyStockJob>()
        .AddSingleton<StockOverview>()
        .AddSingleton<StockDocuments>()
        .AddSingleton<OpeningBalanceService>()
        .AddSingleton<OpeningBalanceImport>()
        .AddSingleton<CorrectionDrafts>()
        .AddSingleton<DocumentPosting>()
        .AddSingleton<DocumentWorkflow>()
        .AddSingleton<StockCard>()
        .AddSingleton<StocktakeQueries>()
        .AddSingleton<StocktakeService>()
        .AddSingleton<StocktakeCounting>()
        .AddSingleton<StocktakeApproval>();

    public static IEndpointRouteBuilder MapInventoryEndpoints(this IEndpointRouteBuilder app) => app
        .MapBatchEndpoints()
        .MapAllocationEndpoints()
        .MapStockEndpoints()
        .MapReorderEndpoints()
        .MapReconciliationEndpoints()
        .MapOpeningBalanceEndpoints()
        .MapCorrectionEndpoints()
        .MapStocktakeEndpoints();
}
