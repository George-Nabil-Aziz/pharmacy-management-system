using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>A sale has a copy of the patient's name for the receipt. It goes when the patient is anonymized (US-07-17).</summary>
public sealed class PatientNamesOnSales : IPatientDocuments
{
    public Task AnonymizeAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> patientIds, string replacementName, CancellationToken cancellationToken)
        => DbSession.Join(transaction, cancellationToken).ExecuteAsync("UPDATE sales.sales SET patient_name = @name WHERE organization_id = @o AND patient_id = ANY(@p)",
            ("name", replacementName), ("o", organizationId), ("p", patientIds.ToArray()));
}
