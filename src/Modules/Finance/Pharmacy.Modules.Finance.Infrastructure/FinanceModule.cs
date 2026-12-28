using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Finance.Infrastructure.Reports;

namespace Pharmacy.Modules.Finance.Infrastructure;

/// <summary>Registers the Finance module: its services and its endpoints.</summary>
public static class FinanceModule
{
    public static IServiceCollection AddFinanceModule(this IServiceCollection services)
        => services
            .AddSingleton<ReportRunner>()
            .AddSingleton<DailySalesReport>()
            .AddSingleton<ProfitReport>()
            .AddSingleton<CashReconciliationReport>()
            .AddSingleton<ValuationReport>()
            .AddSingleton<NearExpiryReport>()
            .AddSingleton<SupplierAgingReport>();

    public static IEndpointRouteBuilder MapFinanceEndpoints(this IEndpointRouteBuilder app) => app.MapReportEndpoints();
}
