using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Events;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Platform.Infrastructure.Audit;
using Pharmacy.Modules.Platform.Infrastructure.Notifications;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>Registers the Platform module: its services and its endpoints.</summary>
public static class PlatformModule
{
    public static IServiceCollection AddPlatformModule(this IServiceCollection services)
    {
        services.AddSingleton<IBackgroundJob, IdempotencyCleanupJob>();
        services.AddSingleton<AuditSearch>();
        services.AddSingleton<UserPreferences>();
        services.AddSingleton<NotificationCenter>();
        services.AddSingleton<IDomainEventSubscriber<NotificationRequested>, NotificationWriter>();
        services.AddSingleton<IBackgroundJob, NotificationPurgeJob>();
        services.AddSingleton<FileExports>();
        services.AddSingleton<IBackgroundJob, FileExportJob>();
        services.TryAddSingleton<IDomainEventPublisher, InProcessDomainEventPublisher>();
        return services;
    }

    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        PlatformEndpoints.Map(app);
        ExportEndpoints.Map(app);
        return app;
    }
}
