using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Patients.Infrastructure.Consents;
using Pharmacy.Modules.Patients.Infrastructure.Endpoints;
using Pharmacy.Modules.Patients.Infrastructure.Medical;
using Pharmacy.Modules.Patients.Infrastructure.Profiles;

namespace Pharmacy.Modules.Patients.Infrastructure;

/// <summary>Registers the Patients module: its services and its endpoints.</summary>
public static class PatientsModule
{
    public static IServiceCollection AddPatientsModule(this IServiceCollection services)
        => services
            .AddSingleton<PatientService>()
            .AddSingleton<NationalIdProtector>()
            .AddSingleton<PatientAnonymization>()
            .AddSingleton<PatientSearch>()
            .AddSingleton<PatientDuplicates>()
            .AddSingleton<PatientMerge>()
            .AddSingleton<ConsentService>()
            .AddSingleton<IPatientConsents>(sp => sp.GetRequiredService<ConsentService>())
            .AddSingleton<MedicalAccessLog>()
            .AddSingleton<IMedicalAccessLog>(sp => sp.GetRequiredService<MedicalAccessLog>())
            .AddSingleton<IPatientDirectory, PatientDirectory>()
            .AddSingleton<MedicalRecords>()
            .AddSingleton<AllergyService>()
            .AddSingleton<ConditionService>()
            .AddSingleton<NoteService>()
            .AddSingleton<IFileExportKind, PatientDataExport>()
            .AddSingleton<PatientDataRequests>()
            .AddSingleton<PatientTimeline>()
            .AddSingleton<ISalePatients, SalePatients>();

    public static IEndpointRouteBuilder MapPatientsEndpoints(this IEndpointRouteBuilder app)
        => app.MapPatientEndpoints().MapMedicalEndpoints();
}
