using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;
using Pharmacy.Modules.Prescriptions.Infrastructure.Endpoints;
using Pharmacy.Modules.Prescriptions.Infrastructure.Prescribers;
using Pharmacy.Modules.Prescriptions.Infrastructure.Registration;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <summary>Registers the Prescriptions module: its services and its endpoints.</summary>
public static class PrescriptionsModule
{
    public static IServiceCollection AddPrescriptionsModule(this IServiceCollection services)
        => services
            .AddSingleton<PrescriberService>()
            .AddSingleton<PrescriptionReader>()
            .AddSingleton<PrescriptionChanges>()
            .AddSingleton<PrescriptionItemService>()
            .AddSingleton<PrescriptionService>()
            .AddSingleton<AttachmentService>();

    public static IEndpointRouteBuilder MapPrescriptionsEndpoints(this IEndpointRouteBuilder app)
        => app.MapPrescriberEndpoints().MapPrescriptionEndpoints().MapAttachmentEndpoints();
}
