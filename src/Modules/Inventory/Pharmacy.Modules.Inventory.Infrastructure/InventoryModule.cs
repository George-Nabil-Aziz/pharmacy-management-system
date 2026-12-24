using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Pharmacy.Modules.Inventory.Infrastructure;

/// <summary>Registers the Inventory module: its services and its endpoints.</summary>
public static class InventoryModule
{
    public static IServiceCollection AddInventoryModule(this IServiceCollection services) => services;

    public static IEndpointRouteBuilder MapInventoryEndpoints(this IEndpointRouteBuilder app) => app;
}
