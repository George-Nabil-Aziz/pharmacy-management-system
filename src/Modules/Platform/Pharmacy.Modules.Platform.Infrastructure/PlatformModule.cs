using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Platform.Infrastructure.Audit;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>Registers the Platform module: its services and its endpoints.</summary>
public static class PlatformModule
{
    public static IServiceCollection AddPlatformModule(this IServiceCollection services)
    {
        services.AddSingleton<IBackgroundJob, IdempotencyCleanupJob>();
        services.AddSingleton<AuditSearch>();
        services.AddSingleton<UserPreferences>();
        return services;
    }

    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        PlatformEndpoints.Map(app);
        return app;
    }
}
