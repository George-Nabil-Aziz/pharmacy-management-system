namespace Pharmacy.Modules.Prescriptions.Contracts;

/// <param name="Endpoint">Method and route pattern, for the access log.</param>
/// <param name="BusinessDate">Today in the branch.</param>
/// <param name="WithMedicalDetail">The user holds <c>patients.medical.read</c>.</param>
public sealed record DispensableQuery(Guid OrganizationId, Guid BranchId, Guid UserId, string UserName, string Endpoint, string CorrelationId, DateOnly BusinessDate, bool WithMedicalDetail);

/// <summary>An item in base units. Removed items are left out.</summary>
public sealed record DispensableItem(Guid ItemId, int LineNo, Guid MedicineId, string? Dosage, string? Frequency, string? Instructions, int PrescribedQuantityBaseUnits, int DispensedQuantityBaseUnits, int RemainingQuantityBaseUnits);

public sealed record DispensablePrescription(Guid Id, string Number, string Status, Guid? PatientId, string? PatientName, string PrescriberName, DateOnly ExpiresOn, IReadOnlyList<DispensableItem> Items)
{
    public required PrescriptionAlerts Alerts { get; init; }
}

/// <param name="Kind">The name of an <c>ErrorKind</c>.</param>
public sealed record PrescriptionFailure(string Code, string Message, string Kind);

public sealed record DispensableResult(DispensablePrescription? Prescription, PrescriptionFailure? Failure);

/// <summary>What the POS may load into a cart (FR-08-029).</summary>
public interface IDispensablePrescriptions
{
    /// <summary>A verified, valid prescription of the branch with what remains of it. Reading it is written to the access log of the patient.</summary>
    Task<DispensableResult> GetAsync(DispensableQuery query, Guid prescriptionId, CancellationToken cancellationToken);
}
