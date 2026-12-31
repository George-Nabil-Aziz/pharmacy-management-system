using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Sales.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;
using Pharmacy.Modules.Sales.Infrastructure.Endpoints;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;
using Pharmacy.Modules.Sales.Infrastructure.Reporting;
using Pharmacy.Modules.Sales.Infrastructure.Returns;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure;

/// <summary>Registers the Sales module: its services and its endpoints.</summary>
public static class SalesModule
{
    public static IServiceCollection AddSalesModule(this IServiceCollection services)
        => services
            .AddSingleton<CashLedger>()
            .AddSingleton<CashSessionService>()
            .AddSingleton<CashInOut>()
            .AddSingleton<CashSessionCloser>()
            .AddSingleton<CashSessionReports>()
            .AddSingleton<IExpenseCash, ExpenseCashMovements>()
            .AddSingleton<ISalesAnalysis, SalesAnalysis>()
            .AddSingleton<ISalesReporting, SalesReporting>()
            .AddSingleton<PosMedicines>()
            .AddSingleton<CartReader>()
            .AddSingleton<DiscountApprovals>()
            .AddSingleton<QuoteService>()
            .AddSingleton<LinkedPatients>()
            .AddSingleton<PrescriptionCarts>()
            .AddSingleton<ISaleReturnNumbers, DispensedReturns>()
            .AddSingleton<SaleCompletion>()
            .AddSingleton<SaleVoiding>()
            .AddSingleton<SaleQueries>()
            .AddSingleton<InvoiceSnapshots>()
            .AddSingleton<DispensingLabels>()
            .AddSingleton<PatientHistory>()
            .AddSingleton<IPatientDocuments, PatientNamesOnSales>()
            .AddSingleton<IPatientExportSection, PatientExportSales>()
            .AddSingleton<IPatientTimelineSource, PatientTimelineSales>()
            .AddSingleton<ReturnQuotes>()
            .AddSingleton<SalesReturns>()
            .AddSingleton<ReturnInspection>()
            .AddSingleton<ReturnQueries>()
            .AddSingleton<ReceiptPrinting>()
            .AddSingleton<IStockDocumentNumbers, SaleNumbers>()
            .AddSingleton<IStockDocumentNumbers, ReturnNumbers>()
            .AddSingleton<IBackgroundJob, OpenSessionNoticeJob>()
            .AddSingleton<IOpenCashSessionCheck, OpenCashSessionCheck>();

    public static IEndpointRouteBuilder MapSalesEndpoints(this IEndpointRouteBuilder app)
        => app.MapCashSessionEndpoints().MapPosEndpoints().MapSaleEndpoints().MapReturnEndpoints().MapPatientHistoryEndpoints();
}
