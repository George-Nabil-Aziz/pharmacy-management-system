using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Pharmacy.Modules.Sales.Infrastructure;

/// <summary>Registers the Sales module: its services and its endpoints.</summary>
public static class SalesModule
{
    public static IServiceCollection AddSalesModule(this IServiceCollection services) => services;

    public static IEndpointRouteBuilder MapSalesEndpoints(this IEndpointRouteBuilder app) => app;
}
