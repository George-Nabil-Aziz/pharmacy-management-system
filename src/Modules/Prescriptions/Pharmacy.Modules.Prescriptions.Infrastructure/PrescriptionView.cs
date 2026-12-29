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

/// <summary>What a sale took from one batch for an item, or gave back when it was voided (FR-08-022).</summary>
/// <param name="QuantityBaseUnits">Negative for a void.</param>
/// <param name="RoundingExcessBaseUnits">Part of the quantity above what remained, because the pack cannot be split.</param>
/// <param name="PharmacistUserId">Who completed the sale, or voided it.</param>
/// <param name="ReturnNumbers">Completed returns of the sale line. They do not change what was dispensed (FR-08-038).</param>
public sealed record DispensingRecordView(
    Guid Id, Guid PrescriptionItemId, Guid SaleId, string SaleNumber, Guid SaleLineId, Guid MedicineId, Guid BatchId, string BatchNumber, DateOnly ExpiryDate, int QuantityBaseUnits, int RoundingExcessBaseUnits,
    int FillNumber, Guid PharmacistUserId, string PharmacistName, DateTimeOffset DispensedAt, Guid? ReversesDispensingRecordId)
{
    public IReadOnlyList<string> ReturnNumbers { get; init; } = [];
}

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
    int RefillsAllowed,
    int RefillsUsed,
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

    /// <summary>0 is the first dispensing, 1 the first refill. The quantities of the items are those of this fill.</summary>
    public int CurrentFillNumber => RefillsUsed;

    public IReadOnlyList<ItemView> Items { get; init; } = [];

    /// <summary>Items that were taken off the prescription; they count nowhere (US-08-04-AC5).</summary>
    public IReadOnlyList<ItemView> RemovedItems { get; init; } = [];

    public IReadOnlyList<AttachmentView> Attachments { get; init; } = [];

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<DispensingRecordView> DispensingRecords { get; init; } = [];

    /// <summary>Oldest first.</summary>
    public IReadOnlyList<StatusChange> History { get; init; } = [];
}
