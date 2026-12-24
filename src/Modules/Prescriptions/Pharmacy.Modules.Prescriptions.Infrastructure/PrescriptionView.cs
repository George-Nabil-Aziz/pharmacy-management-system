using System.Text.Json.Serialization;
using Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <param name="IsResolved">False for a medicine name typed as text: it must be resolved to a catalog medicine before verification.</param>
/// <param name="PrescribedQuantityBaseUnits">Null until the item is resolved, like the remaining quantity.</param>
public sealed record ItemView(
    Guid Id,
    int LineNo,
    Guid? MedicineId,
    string? MedicineNameEn,
    string? MedicineNameAr,
    string? StrengthText,
    string? PrescriptionClass,
    string? FreeTextMedicineName,
    bool IsResolved,
    Guid? ResolvedBy,
    DateTimeOffset? ResolvedAt,
    string? Dosage,
    string? Frequency,
    int? DurationDays,
    string? Route,
    string? Instructions,
    int PrescribedQuantity,
    string PrescribedUnit,
    int? PrescribedQuantityBaseUnits,
    int DispensedQuantityBaseUnits,
    int? RemainingQuantityBaseUnits,
    bool IsRemoved)
{
    /// <summary>Verifying a prescription confirms each of its items, so this is the verification of the prescription.</summary>
    public Guid? ItemVerifiedBy { get; init; }

    public DateTimeOffset? ItemVerifiedAt { get; init; }

    /// <summary>The ETag of the prescription: there is one for the prescription and all its items.</summary>
    [JsonIgnore]
    public string ETag { get; init; } = "";
}

/// <param name="ChangedBy">Null when the system changed the status.</param>
public sealed record StatusChange(string? FromStatus, string ToStatus, Guid? ChangedBy, string? ChangedByName, DateTimeOffset ChangedAt, string? Reason);

/// <param name="ExpiresOn">The last valid day.</param>
public sealed record PrescriptionView(
    Guid Id,
    Guid BranchId,
    string Number,
    string Status,
    Guid? PatientId,
    string? PatientName,
    Guid PrescriberId,
    string PrescriberNameSnapshot,
    string? PrescriberLicenseSnapshot,
    DateOnly PrescriptionDate,
    int ValidityDays,
    DateOnly ExpiresOn,
    string? Notes,
    Guid? VerifiedBy,
    DateTimeOffset? VerifiedAt,
    int? ChecklistVersion,
    string? CancelReason,
    Guid? CancelledBy,
    DateTimeOffset? CancelledAt,
    Guid CreatedBy,
    DateTimeOffset CreatedAt,
    [property: JsonIgnore] string ETag)
{
    public bool LicenseVerified { get; }

    public IReadOnlyList<ItemView> Items { get; init; } = [];

    /// <summary>Items that were taken off the prescription; they count nowhere (US-08-04-AC5).</summary>
    public IReadOnlyList<ItemView> RemovedItems { get; init; } = [];

    public IReadOnlyList<AttachmentView> Attachments { get; init; } = [];

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<StatusChange> History { get; init; } = [];
}
