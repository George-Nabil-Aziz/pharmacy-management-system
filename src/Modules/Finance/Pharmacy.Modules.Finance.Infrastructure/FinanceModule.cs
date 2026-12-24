using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Pharmacy.Modules.Finance.Infrastructure;

/// <summary>Registers the Finance module: its services and its endpoints.</summary>
public static class FinanceModule
{
    public static IServiceCollection AddFinanceModule(this IServiceCollection services) => services;

    public static IEndpointRouteBuilder MapFinanceEndpoints(this IEndpointRouteBuilder app) => app;
}
