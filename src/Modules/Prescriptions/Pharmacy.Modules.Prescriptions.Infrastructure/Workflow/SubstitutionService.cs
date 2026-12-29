using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;
using Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;
using Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

/// <param name="SubstituteQuantityBaseUnits">Units of the substitute for everything that remains of the item. The pharmacist decides it; the system knows no equivalence.</param>
/// <param name="Reason"><c>GenericSubstitution</c>, <c>OutOfStock</c>, <c>PatientRequest</c> or <c>Other</c> with a text.</param>
public sealed record SubstitutionInput(Guid? SubstituteMedicineId, int? SubstituteQuantityBaseUnits, string? Reason, string? ReasonText, bool? PatientConsentObtained);

/// <summary>
/// Records that a pharmacist gives another medicine for the rest of an item (US-08-16). It is off until REG-08 is answered. A decision
/// that was made while it was allowed stays valid, like the validity of a prescription; a new one for the item ends it.
/// </summary>
public sealed class SubstitutionService(Db db, PrescriptionChanges changes, ISettingsReader settings, ICatalogQueries catalog, IMedicineAlternatives alternatives, IMalwareScanner scanner, TimeProvider clock)
{
    private const string Other = "Other";

    public async Task<Result<SubstitutionView>> RecordAsync(BranchAccess access, Guid prescriptionId, Guid itemId, SubstitutionInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var organizationId = access.Actor.OrganizationId;
        if (await FindMedicineAsync(access, prescriptionId, itemId, ct) is not { } original)
        {
            return Result<SubstitutionView>.Failure(PrescriptionErrors.NotFound);
        }

        if (!await settings.GetAsync(PharmacySettings.AllowGenericSubstitution, organizationId, access.BranchId, ct))
        {
            return Result<SubstitutionView>.Failure(PrescriptionErrors.SubstitutionDisabled);
        }

        input = input with { ReasonText = Text.Clean(input.ReasonText) };
        if (Check(input, await settings.GetAsync(PharmacySettings.RequireConsentForSubstitution, organizationId, access.BranchId, ct)) is { } invalid)
        {
            return Result<SubstitutionView>.Failure(invalid);
        }

        var enforce = await settings.GetAsync(PharmacySettings.EnforcePrescriptionForRxOnly, organizationId, access.BranchId, ct);
        var listed = await alternatives.FindActiveAsync(organizationId, original, ct) ?? []; // on its own connection, so before the transaction
        var id = Guid.CreateVersion7();
        var result = await changes.RunAsync(access, prescriptionId, ifMatch, async (s, prescription) =>
        {
            if (prescription.Status is not (PrescriptionStatus.Verified or PrescriptionStatus.PartiallyDispensed))
            {
                return PrescriptionErrors.InvalidStatus;
            }

            if (Validity.IsExpired(prescription.ExpiresOn, access.Today(clock)))
            {
                return PrescriptionErrors.Expired;
            }

            var substitute = (await catalog.GetMedicinesAsync(organizationId, access.BranchId, [input.SubstituteMedicineId!.Value], s.Transaction, s.Ct)).GetValueOrDefault(input.SubstituteMedicineId.Value);
            if (substitute is not { IsActive: true } || substitute.Id == original)
            {
                return PrescriptionErrors.SubstitutionInvalid;
            }

            // The substitute needs what the prescription would need if it had been prescribed (FR-08-042).
            string[] classes = [substitute.PrescriptionClass];
            var error = prescription.PatientId is null && ItemRequirements.NeedsPatient(classes, enforce) ? PrescriptionErrors.PatientRequired
                : ItemRequirements.HasControlled(classes) && prescription.RefillsUsed > 0 ? PrescriptionErrors.RefillControlled
                : ItemRequirements.HasControlled(classes) && !(await AttachmentService.ListAsync(s, access, prescriptionId, scanner)).Any(a => ScanStatus.IsUsable(a.ScanStatus)) ? PrescriptionErrors.AttachmentRequired
                : null;
            if (error is not null)
            {
                return error;
            }

            // What the earlier decision used is rounded up now, so the new one covers whole units that nobody got.
            var free = (await ItemBalances.ReadAsync(s, organizationId, [itemId]))[itemId].Free;
            if (free == 0)
            {
                return PrescriptionErrors.NothingRemains;
            }

            var now = clock.GetUtcNow();
            await ItemBalances.EndAsync(s, organizationId, "prescription_item_id", itemId, now);
            var isListed = listed.Contains(substitute.Id);
            await s.ExecuteAsync("""
                INSERT INTO prescriptions.prescription_item_substitutions (id, organization_id, branch_id, prescription_id, prescription_item_id, fill_number, prescribed_medicine_id, substitute_medicine_id,
                    item_quantity_base_units, substitute_quantity_base_units, reason, reason_text, patient_consent_obtained, is_catalog_alternative, approved_by, approved_by_name, approved_at)
                VALUES (@id, @o, @b, @p, @item, @fill, @prescribed, @substitute, @free, @quantity, @reason, @text, @consent, @listed, @u, @name, @now)
                """, ("id", id), ("o", organizationId), ("b", access.BranchId), ("p", prescriptionId), ("item", itemId), ("fill", prescription.RefillsUsed), ("prescribed", original), ("substitute", substitute.Id),
                ("free", free), ("quantity", input.SubstituteQuantityBaseUnits), ("reason", input.Reason), ("text", input.ReasonText), ("consent", input.PatientConsentObtained ?? false), ("listed", isListed),
                ("u", access.Actor.UserId), ("name", access.Actor.FullName), ("now", now));
            await ItemBalances.CountAsync(s, organizationId, [itemId], now);
            await s.ExecuteAsync("UPDATE prescriptions.prescriptions SET updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @p", ("now", now), ("u", access.Actor.UserId), ("o", organizationId), ("p", prescriptionId));
            await s.AuditAsync(access.Actor, "PRESCRIPTIONS.SUBSTITUTED", "Prescription", prescriptionId, after: new
            {
                itemId, substitutionId = id, prescribedMedicineId = original, substituteMedicineId = substitute.Id, itemQuantity = free, substituteQuantity = input.SubstituteQuantityBaseUnits, input.Reason,
                patientConsentObtained = input.PatientConsentObtained ?? false, isCatalogAlternative = isListed,
            }, branchId: access.BranchId);
            return null;
        }, ct);
        return result.IsSuccess
            ? Result<SubstitutionView>.Success(result.Value!.Items.SelectMany(i => i.Substitutions).Single(u => u.Id == id))
            : Result<SubstitutionView>.Failure(result.Error!);
    }

    private static Error? Check(SubstitutionInput input, bool consentRequired)
    {
        var errors = new FieldErrors();
        errors.AddIf(input.SubstituteMedicineId is null, "substituteMedicineId", "COMMON.REQUIRED");
        errors.AddIf(!ItemQuantity.IsValid(input.SubstituteQuantityBaseUnits), "substituteQuantityBaseUnits", "PRESCRIPTIONS.QUANTITY_INVALID");
        errors.AddIf(input.Reason is not ("GenericSubstitution" or "OutOfStock" or "PatientRequest" or Other), "reason", "COMMON.VALUE_INVALID");
        return errors.ToError()
            ?? (input.ReasonText is { Length: < 5 or > 500 } || (input.ReasonText is null && input.Reason == Other) ? PrescriptionErrors.SubstitutionReasonRequired : null)
            ?? (consentRequired && input.PatientConsentObtained != true ? PrescriptionErrors.ConsentRequired : null);
    }

    /// <summary>The prescribed medicine. It cannot change before the transaction: that would change the ETag.</summary>
    private async Task<Guid?> FindMedicineAsync(BranchAccess access, Guid prescriptionId, Guid itemId, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await s.ScalarAsync<Guid?>("SELECT medicine_id FROM prescriptions.prescription_items WHERE organization_id = @o AND branch_id = @b AND prescription_id = @p AND id = @id AND NOT is_removed",
            ("o", access.Actor.OrganizationId), ("b", access.BranchId), ("p", prescriptionId), ("id", itemId));
    }
}
