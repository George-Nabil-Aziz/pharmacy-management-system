using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Pharmacy.Modules.Procurement.Infrastructure;

/// <summary>Registers the Procurement module: its services and its endpoints.</summary>
public static class ProcurementModule
{
    public static IServiceCollection AddProcurementModule(this IServiceCollection services) => services;

    public static IEndpointRouteBuilder MapProcurementEndpoints(this IEndpointRouteBuilder app) => app;
}
