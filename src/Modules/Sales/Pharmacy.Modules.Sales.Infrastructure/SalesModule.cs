using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;
using Pharmacy.Modules.Sales.Infrastructure.Endpoints;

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
            .AddSingleton<IOpenCashSessionCheck, OpenCashSessionCheck>();

    public static IEndpointRouteBuilder MapSalesEndpoints(this IEndpointRouteBuilder app)
        => app.MapCashSessionEndpoints();
}
