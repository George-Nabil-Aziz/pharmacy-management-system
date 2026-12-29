using System.Data.Common;

namespace Pharmacy.Modules.Prescriptions.Contracts;

/// <summary>Who dispenses, where and when. Dispensing happens only through a sale, so moment and business date are those of the sale.</summary>
public sealed record DispensingContext(
    Guid OrganizationId, Guid BranchId, string BranchCode, Guid UserId, string UserName, string CorrelationId, DateTimeOffset At, DateOnly BusinessDate);

/// <summary>A cart line that is sold against an item of a prescription.</summary>
/// <param name="CartLine">Index of the line, to name it when it is refused.</param>
/// <param name="RoundingReason"><c>PackRounding</c>: a whole pack is dispensed for a smaller rest (FR-08-033).</param>
public sealed record LinkedLine(int CartLine, Guid PrescriptionItemId, Guid MedicineId, bool IsControlled, int QuantityBaseUnits, int PackSize, bool AllowSplitPack, string? RoundingReason);

/// <summary>What the sale does to an item. Base units.</summary>
/// <param name="RemainingAfter">Left to dispense after the sale.</param>
/// <param name="Excess">Dispensed of the prescribed medicine above what remained, because the pack cannot be split.</param>
/// <param name="SubstitutionId">The approval that lets the sale dispense another medicine; null when only the prescribed one is sold.</param>
/// <param name="SubstituteExcess">Like <paramref name="Excess"/>, in units of the substitute.</param>
/// <param name="EndsSubstitution">Nothing more can be given of the substitute after the sale, although not all of it was.</param>
public sealed record PlannedItem(
    Guid PrescriptionItemId, string PrescriptionNumber, int RemainingAfter, Guid PrescribedMedicineId, int Excess, Guid? SubstitutionId, int SubstituteExcess, bool EndsSubstitution);

/// <param name="PatientId">The patient of the prescriptions, who becomes the patient of the sale; null when they have none.</param>
public sealed record DispensingPlan(Guid? PatientId, IReadOnlyDictionary<Guid, PlannedItem> Items);

/// <param name="Code">A <c>PRESCRIPTIONS.*</c> code of SPEC-08 §12.</param>
public sealed record RefusedLine(int CartLine, string Code);

/// <param name="Plan">Null when a line is refused.</param>
public sealed record DispensingCheck(DispensingPlan? Plan, IReadOnlyList<RefusedLine> Refused);

/// <summary>What a sale line took from one batch. Medicine and batch are copied to the dispensing record and the controlled register.</summary>
public sealed record DispensedBatch(
    Guid PrescriptionItemId, Guid SaleLineId, Guid SaleLineAllocationId, Guid BatchId, string BatchNumber, DateOnly ExpiryDate,
    Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, string? StrengthText, bool IsControlled, int QuantityBaseUnits);

/// <summary>Dispensing against prescriptions as a part of a sale (US-08-12 to US-08-15). Every method works in the caller's transaction and never commits.</summary>
public interface IPrescriptionDispensing
{
    /// <summary>
    /// Locks the prescriptions and items of the lines until the transaction ends and checks them. Call it before any stock is
    /// locked (FR-08-032): a simultaneous sale waits here and then sees what this one left, so together they can never dispense
    /// more than was prescribed.
    /// </summary>
    /// <param name="patientId">The patient chosen for the sale; null accepts the one of the prescription.</param>
    Task<DispensingCheck> LockAsync(DbTransaction transaction, DispensingContext context, Guid? patientId, IReadOnlyList<LinkedLine> lines, CancellationToken cancellationToken);

    /// <summary>Records what a sale dispensed, with the entries of the controlled register. Call it after the stock is posted.</summary>
    /// <param name="readOnHand">
    /// Reads the stock of the branch for every controlled medicine of the sale, in base units. It is called only when the register
    /// needs it, and after the register was locked: read earlier, it could miss what a simultaneous sale or void of the same
    /// medicine took from or gave to another batch, and the register cannot be corrected later.
    /// </param>
    Task RecordAsync(
        DbTransaction transaction, DispensingContext context, DispensingPlan plan, Guid saleId, string saleNumber, IReadOnlyList<DispensedBatch> batches, Func<Task<IReadOnlyDictionary<Guid, int>>> readOnHand, CancellationToken cancellationToken);

    /// <summary>Locks the prescriptions and items that a sale dispensed, before the stock of its void is locked.</summary>
    Task LockSaleAsync(DbTransaction transaction, Guid organizationId, Guid saleId, CancellationToken cancellationToken);

    /// <summary>
    /// Takes back everything a voided sale dispensed, with compensating records and register entries (FR-08-037). Does nothing
    /// for a sale without a prescription. Call <see cref="LockSaleAsync"/> first.
    /// </summary>
    /// <param name="readOnHand">As for <see cref="RecordAsync"/>, with the stock after the void.</param>
    Task ReverseAsync(DbTransaction transaction, DispensingContext context, Guid saleId, string saleNumber, Func<Task<IReadOnlyDictionary<Guid, int>>> readOnHand, CancellationToken cancellationToken);
}
