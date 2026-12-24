using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>Registers the Platform module: its services and its endpoints.</summary>
public static class PlatformModule
{
    public static IServiceCollection AddPlatformModule(this IServiceCollection services)
    {
        services.AddSingleton<IBackgroundJob, IdempotencyCleanupJob>();
        return services;
    }

    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app) => app;
}
