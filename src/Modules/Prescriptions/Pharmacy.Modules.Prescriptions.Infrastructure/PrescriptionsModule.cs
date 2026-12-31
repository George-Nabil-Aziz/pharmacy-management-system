using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;
using Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;
using Pharmacy.Modules.Prescriptions.Infrastructure.Endpoints;
using Pharmacy.Modules.Prescriptions.Infrastructure.Prescribers;
using Pharmacy.Modules.Prescriptions.Infrastructure.Registration;
using Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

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
            .AddSingleton<AttachmentService>()
            .AddSingleton<AllergyAlerts>()
            .AddSingleton<IAcknowledgedAlerts>(s => s.GetRequiredService<AllergyAlerts>())
            .AddSingleton<PrescriptionWorkflow>()
            .AddSingleton<SubstitutionService>()
            .AddSingleton<PrescriptionSearch>()
            .AddSingleton<ControlledRegister>()
            .AddSingleton<IPrescriptionDispensing, PrescriptionDispensing>()
            .AddSingleton<IPrescriptionItems, PrescriptionItems>()
            .AddSingleton<IPatientDocuments, PatientPrescriptionGuard>()
            .AddSingleton<IPatientExportSection, PatientExportPrescriptions>()
            .AddSingleton<IPatientTimelineSource, PatientTimelinePrescriptions>()
            .AddSingleton<IDispensablePrescriptions, DispensablePrescriptions>()
            .AddSingleton<IPrescribedDoses, PrescribedDoses>()
            .AddSingleton<IBackgroundJob, ExpiryJob>()
            .AddSingleton<IBackgroundJob, AttachmentScanJob>();

    public static IEndpointRouteBuilder MapPrescriptionsEndpoints(this IEndpointRouteBuilder app)
        => app.MapPrescriberEndpoints().MapPrescriptionEndpoints().MapWorkflowEndpoints().MapAttachmentEndpoints().MapRegisterEndpoints();
}
