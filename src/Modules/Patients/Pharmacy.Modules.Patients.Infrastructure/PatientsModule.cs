using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Pharmacy.Modules.Patients.Infrastructure;

/// <summary>Registers the Patients module: its services and its endpoints.</summary>
public static class PatientsModule
{
    public static IServiceCollection AddPatientsModule(this IServiceCollection services) => services;

    public static IEndpointRouteBuilder MapPatientsEndpoints(this IEndpointRouteBuilder app) => app;
}
