namespace Pharmacy.Modules.Prescriptions.Contracts;

/// <summary>How the patient takes the medicine of an item, as it was registered.</summary>
/// <param name="PatientId">Null for a prescription without a patient.</param>
/// <param name="MedicineId">The prescribed medicine; a sale can have dispensed another one instead.</param>
public sealed record PrescribedDose(
    Guid ItemId, string PrescriptionNumber, Guid? PatientId, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, string? StrengthText, string? Dosage, string? Frequency, string? Route, string? Instructions);

public sealed record PrescribedDosesResult(IReadOnlyDictionary<Guid, PrescribedDose> Doses, PrescriptionFailure? Failure);

/// <summary>For the labels of dispensed medicines (US-08-18).</summary>
public interface IPrescribedDoses
{
    /// <summary>The doses of these items of the branch. For each patient the reading is written to the access log; without the entry there is no answer.</summary>
    Task<PrescribedDosesResult> FindAsync(DispensableQuery query, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken);
}
