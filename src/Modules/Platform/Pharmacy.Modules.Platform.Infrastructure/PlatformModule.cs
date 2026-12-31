using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.ActionLog;
using Pharmacy.BuildingBlocks.Infrastructure.Events;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Platform.Infrastructure.Audit;
using Pharmacy.Modules.Platform.Infrastructure.Live;
using Pharmacy.Modules.Platform.Infrastructure.Notifications;
using Pharmacy.Modules.Platform.Infrastructure.Operations;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>Registers the Platform module: its services and its endpoints.</summary>
public static class PlatformModule
{
    public static IServiceCollection AddPlatformModule(this IServiceCollection services)
    {
        services.AddSingleton<IBackgroundJob, IdempotencyCleanupJob>();
        services.AddSingleton<ActionLogBuffer>();
        services.AddHostedService<ActionLogWriter>();
        services.AddSingleton<IBackgroundJob, ActionLogMaintenanceJob>();
        services.AddSingleton<ActivitySearch>();
        services.AddSingleton<IBackgroundJob, AuditSealingJob>(); // before the verification, which otherwise finds entries that wait since the last stop
        services.AddSingleton<AuditVerification>();
        services.AddSingleton<IBackgroundJob, AuditVerificationJob>();
        services.AddSingleton<AuditSearch>();
        services.AddSingleton<SuspiciousActivityEvaluator>();
        services.AddSingleton<IBackgroundJob, SuspiciousActivityJob>();
        services.AddSingleton<SuspiciousActivityReport>();
        services.AddSingleton<UserPreferences>();
        services.AddSingleton<NotificationReader>();
        services.AddSingleton<NotificationCenter>();
        services.AddSignalR();
        services.AddSingleton<LiveConnections>();
        services.AddSingleton<NotificationPush>();
        services.AddHostedService(sp => sp.GetRequiredService<NotificationPush>());
        services.AddSingleton<ConnectionGuard>();
        services.AddHostedService(sp => sp.GetRequiredService<ConnectionGuard>());
        services.AddSingleton<NotificationRules>();
        services.AddSingleton<IDomainEventSubscriber<NotificationRequested>, NotificationWriter>();
        services.AddSingleton<IBackgroundJob, NotificationPurgeJob>();
        services.AddSingleton<IBackgroundJob, NotificationDeliveryJob>();
        services.AddSingleton<NotificationPreferences>();
        services.AddSingleton(new AuditExportLimit());
        services.AddSingleton<AuditExport>();
        services.AddSingleton<IFileExportKind>(sp => sp.GetRequiredService<AuditExport>());
        services.AddSingleton<FileExports>();
        services.AddSingleton<IBackgroundJob, FileExportJob>();
        services.AddSingleton<PlatformHealth>();
        services.AddSingleton<JobMonitor>();
        services.AddSingleton<BackupMonitor>();
        services.AddSingleton<IBackgroundJob, JobAlertJob>();
        services.TryAddSingleton<IDomainEventPublisher, InProcessDomainEventPublisher>();
        return services;
    }

    public static IEndpointRouteBuilder MapPlatformEndpoints(this IEndpointRouteBuilder app)
    {
        PlatformEndpoints.Map(app);
        ExportEndpoints.Map(app);
        NotificationRuleEndpoints.Map(app);
        OperationsEndpoints.Map(app);

        // Only WebSockets: a browser or a network without them asks every minute instead. The line also ends with its access token.
        app.MapHub<NotificationHub>(NotificationHub.Path, o =>
        {
            o.Transports = HttpTransportType.WebSockets;
            o.CloseOnAuthenticationExpiration = true;
        }).RequirePermission(NotificationRules.ReadPermission);
        return app;
    }
}
