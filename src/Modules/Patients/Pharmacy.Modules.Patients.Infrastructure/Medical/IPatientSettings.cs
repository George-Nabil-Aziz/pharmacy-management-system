using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <summary>The organization settings this module needs.</summary>
public interface IPatientSettings
{
    /// <summary>Setting <c>RequireConsentForMedicalData</c> (default: true).</summary>
    Task<bool> RequireConsentForMedicalDataAsync(Guid organizationId, CancellationToken cancellationToken);
}

/// <summary>
/// TEMPORARY until Organization.Contracts offers a settings reader: reads the row of the other module directly. Replace
/// the registration in <see cref="PatientsModule"/> and delete this class.
/// </summary>
public sealed class TemporaryPatientSettings(Db db) : IPatientSettings
{
    public async Task<bool> RequireConsentForMedicalDataAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.ScalarAsync<string>("SELECT value::text FROM org.organization_settings WHERE organization_id = @o AND key = 'RequireConsentForMedicalData'", ("o", organizationId)) != "false";
    }
}
