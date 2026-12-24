using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>Registers the Platform module: its services and its endpoints.</summary>
public static class PlatformModule
{
    public static IServiceCollection AddPlatformModule(this IServiceCollection services) => services;

    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app) => app;
}
