using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <summary>Registers the Prescriptions module: its services and its endpoints.</summary>
public static class PrescriptionsModule
{
    public static IServiceCollection AddPrescriptionsModule(this IServiceCollection services) => services;

    public static IEndpointRouteBuilder MapPrescriptionsEndpoints(this IEndpointRouteBuilder app) => app;
}
