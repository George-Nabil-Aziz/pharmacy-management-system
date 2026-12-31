using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Finance.Infrastructure.Expenses;
using Pharmacy.Modules.Finance.Infrastructure.Reports;
using Pharmacy.Modules.Finance.Infrastructure.Summaries;

namespace Pharmacy.Modules.Finance.Infrastructure;

/// <summary>Registers the Finance module: its services and its endpoints.</summary>
public static class FinanceModule
{
    public static IServiceCollection AddFinanceModule(this IServiceCollection services)
        => services
            .AddSingleton<ExpenseCategories>()
            .AddSingleton<ExpenseService>()
            .AddSingleton<ExpenseAttachments>()
            .AddSingleton<ExpenseEntries>()
            .AddSingleton<DailyFiguresReader>()
            .AddSingleton<DailySummaries>()
            .AddSingleton<IBackgroundJob, DailySummaryJob>()
            .AddSingleton<ReportRunner>()
            .AddSingleton<ReportExports>()
            .AddSingleton<IFileExportKind, ReportFile>()
            .AddSingleton<IReport, DailySalesReport>()
            .AddSingleton<IReport, ProfitReport>()
            .AddSingleton<IReport, CashReconciliationReport>()
            .AddSingleton<IReport, ValuationReport>()
            .AddSingleton<IReport, NearExpiryReport>()
            .AddSingleton<IReport, ExpensesReport>()
            .AddSingleton<ExpiringStock>()
            .AddSingleton<Dashboard>()
            .AddSingleton<IReport, SalesAnalysisReport>()
            .AddSingleton<IReport, ReturnsReport>()
            .AddSingleton<IReport, TaxSummaryReport>()
            .AddSingleton<IReport, RollForwardReport>()
            .AddSingleton<IReport, LossReport>()
            .AddSingleton<IReport, PurchaseReport>()
            .AddSingleton<IReport, BranchComparisonReport>()
            .AddSingleton<IReport, OperatingSummaryReport>()
            .AddSingleton<IReport, AbcReport>()
            .AddSingleton<IReport, SalesTrendReport>()
            .AddSingleton<IReport, SlowMovingReport>()
            .AddSingleton<IReport, ExpiryForecastReport>()
            .AddSingleton<IReport, SupplierAgingReport>();

    public static IEndpointRouteBuilder MapFinanceEndpoints(this IEndpointRouteBuilder app) => app.MapReportEndpoints().MapExpenseEndpoints();
}
