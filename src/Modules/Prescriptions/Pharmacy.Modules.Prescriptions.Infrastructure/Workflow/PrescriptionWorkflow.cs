using System.Text.Json;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;
using Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;
using Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

public sealed record ItemAcknowledgement(Guid ItemId, bool Verified);

public sealed record VerificationInput(int? ChecklistVersion, VerificationChecklist? Checklist, IReadOnlyList<ItemAcknowledgement?>? ItemAcknowledgements);

/// <summary>Submits, verifies and cancels prescriptions (US-08-07, US-08-08, US-08-10).</summary>
public sealed class PrescriptionWorkflow(PrescriptionChanges changes, AllergyAlerts allergies, ISettingsReader settings, ICatalogQueries catalog, IMalwareScanner scanner, TimeProvider clock)
{
    private sealed record ActiveItem(Guid Id, Guid? MedicineId);

    public async Task<Result<PrescriptionView>> SubmitAsync(BranchAccess access, Guid id, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var enforce = await settings.GetAsync(PharmacySettings.EnforcePrescriptionForRxOnly, access.Actor.OrganizationId, access.BranchId, ct);
        return await changes.RunAsync(access, id, ifMatch, async (s, prescription) =>
        {
            if (prescription.Status != PrescriptionStatus.Draft)
            {
                return PrescriptionErrors.InvalidStatus;
            }

            var items = await ActiveItemsAsync(s, access, id);
            var error = access.CheckDate(clock, prescription.PrescriptionDate, prescription.ValidityDays)
                ?? (items.Count == 0 ? PrescriptionErrors.NoItems : null)
                ?? CheckPatient(prescription, await ClassesAsync(s, access, items), enforce);
            if (error is not null)
            {
                return error;
            }

            await ChangeStatusAsync(s, access, prescription, PrescriptionStatus.PendingVerification, null, "status = @status");
            await s.AuditAsync(access.Actor, "PRESCRIPTIONS.SUBMITTED", "Prescription", id, after: new { itemCount = items.Count }, branchId: access.BranchId);
            return null;
        }, ct);
    }

    public async Task<Result<PrescriptionView>> VerifyAsync(BranchAccess access, Guid id, VerificationInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var enforce = await settings.GetAsync(PharmacySettings.EnforcePrescriptionForRxOnly, access.Actor.OrganizationId, access.BranchId, ct);
        var attachmentForAll = await settings.GetAsync(PharmacySettings.RequireAttachmentForVerification, access.Actor.OrganizationId, access.BranchId, ct);

        // Before the transaction, so that a check that fails cannot break it. An allergy recorded since then stops the sale, which checks again.
        var checkedAlerts = await allergies.ReadAsync(AllergyAlerts.Of(access), id, withDetail: false, ct);
        if (checkedAlerts.Value is not { } alerts)
        {
            return Result<PrescriptionView>.Failure(checkedAlerts.Error!);
        }

        return await changes.RunAsync(access, id, ifMatch, async (s, prescription) =>
        {
            if (prescription.Status != PrescriptionStatus.PendingVerification)
            {
                return PrescriptionErrors.InvalidStatus;
            }

            var items = await ActiveItemsAsync(s, access, id);
            var classes = await ClassesAsync(s, access, items);
            var hasPicture = (await AttachmentService.ListAsync(s, access, id, scanner)).Any(a => ScanStatus.IsUsable(a.ScanStatus)); // nobody can compare with a file that cannot be opened
            var error = Validity.IsExpired(prescription.ExpiresOn, access.Today(clock)) ? PrescriptionErrors.Expired
                : items.Count == 0 ? PrescriptionErrors.NoItems
                : items.Any(i => i.MedicineId is null) ? PrescriptionErrors.ItemUnresolved
                : CheckPatient(prescription, classes, enforce)
                    ?? (ItemRequirements.NeedsAttachment(classes, attachmentForAll) && !hasPicture ? PrescriptionErrors.AttachmentRequired : null)
                    ?? CheckConfirmations(input, items, hasPicture)
                    ?? (alerts.Alerts.Where(a => a.Acknowledgement is null).ToList() is { Count: > 0 } open ? PrescriptionErrors.AlertOverrideRequired(open) : null);
            if (error is not null)
            {
                return error;
            }

            await ChangeStatusAsync(s, access, prescription, PrescriptionStatus.Verified, null,
                "status = @status, verified_by = @u, verified_at = @now, checklist_version = @version, checklist_acknowledgements = @checklist::jsonb",
                ("version", input.ChecklistVersion), ("checklist", JsonSerializer.Serialize(input.Checklist, JsonSerializerOptions.Web)));
            await s.AuditAsync(access.Actor, "PRESCRIPTIONS.VERIFIED", "Prescription", id, after: new { itemCount = items.Count, checklistVersion = input.ChecklistVersion }, branchId: access.BranchId);
            if (alerts.Status == PrescriptionAlerts.Unavailable)
            {
                await s.AuditAsync(access.Actor, "PRESCRIPTIONS.ALLERGY_CHECK_UNAVAILABLE", "Prescription", id, branchId: access.BranchId);
            }

            return null;
        }, ct);
    }

    /// <summary>Stops any further dispensing; what was dispensed stays recorded (FR-08-026).</summary>
    public async Task<Result<PrescriptionView>> CancelAsync(BranchAccess access, Guid id, string? reason, string ifMatch, CancellationToken ct)
    {
        if (Text.Clean(reason) is not { Length: >= 5 and <= 500 } clean)
        {
            return Result<PrescriptionView>.Failure(Errors.Validation(("reason", "PRESCRIPTIONS.CANCEL_REASON_REQUIRED")));
        }

        return await changes.RunAsync(access, id, ifMatch, async (s, prescription) =>
        {
            if (!PrescriptionStatus.IsOpen(prescription.Status))
            {
                return PrescriptionErrors.InvalidStatus;
            }

            await ChangeStatusAsync(s, access, prescription, PrescriptionStatus.Cancelled, clean, "status = @status, cancelled_by = @u, cancelled_at = @now, cancel_reason = @reason", ("reason", clean));
            await s.AuditAsync(access.Actor, "PRESCRIPTIONS.CANCELLED", "Prescription", id, new { status = prescription.Status }, new { status = PrescriptionStatus.Cancelled }, access.BranchId);
            return null;
        }, ct);
    }

    /// <summary>
    /// Starts the next fill of a completely dispensed prescription (US-08-19): everything can be dispensed once more, and the records of
    /// the fills before stay. A prescription with a controlled medicine is never refilled, whatever the setting (safe choice until
    /// REG-01 and REG-02 are answered); the register also knows medicines that were controlled when they were dispensed.
    /// </summary>
    public async Task<Result<PrescriptionView>> StartRefillAsync(BranchAccess access, Guid id, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var allowed = await settings.GetAsync(PharmacySettings.AllowPrescriptionRefills, access.Actor.OrganizationId, access.BranchId, ct);
        return await changes.RunAsync(access, id, ifMatch, async (s, prescription) =>
        {
            (string, object?)[] key = [("o", access.Actor.OrganizationId), ("p", id)];
            var error = !allowed ? PrescriptionErrors.RefillsDisabled
                : prescription.Status != PrescriptionStatus.FullyDispensed ? PrescriptionErrors.InvalidStatus
                : Validity.IsExpired(prescription.ExpiresOn, access.Today(clock)) ? PrescriptionErrors.Expired
                : prescription.RefillsUsed >= prescription.RefillsAllowed ? PrescriptionErrors.NoRefillsRemaining
                : ItemRequirements.HasControlled(await ClassesAsync(s, access, await ActiveItemsAsync(s, access, id)))
                    || await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM prescriptions.controlled_medicine_register_entries WHERE organization_id = @o AND prescription_id = @p)", key) ? PrescriptionErrors.RefillControlled
                : null;
            if (error is not null)
            {
                return error;
            }

            var fill = prescription.RefillsUsed + 1;
            await s.ExecuteAsync("UPDATE prescriptions.prescription_items SET dispensed_quantity_base_units = 0, rounding_excess_base_units = 0 WHERE organization_id = @o AND prescription_id = @p AND NOT is_removed", key);
            await ItemBalances.EndAsync(s, access.Actor.OrganizationId, "prescription_id", id, clock.GetUtcNow()); // every fill is decided, and agreed with the patient, anew
            await ChangeStatusAsync(s, access, prescription, PrescriptionStatus.Verified, $"Refill {fill}", "status = @status, refills_used = @fill", ("fill", fill));
            await s.AuditAsync(access.Actor, "PRESCRIPTIONS.REFILL_STARTED", "Prescription", id, after: new { fillNumber = fill, prescription.RefillsAllowed }, branchId: access.BranchId);
            return null;
        }, ct);
    }

    /// <param name="assignments">Constant SQL; <c>@status</c>, <c>@u</c> and <c>@now</c> are available.</param>
    private async Task ChangeStatusAsync(DbSession s, BranchAccess access, PrescriptionRecord prescription, string status, string? reason, string assignments, params (string, object?)[] parameters)
    {
        var now = clock.GetUtcNow();
        await s.ExecuteAsync($"UPDATE prescriptions.prescriptions SET {assignments}, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @id",
            [("status", status), ("now", now), ("u", access.Actor.UserId), ("o", access.Actor.OrganizationId), ("id", prescription.Id), .. parameters]);
        await PrescriptionRecord.AddHistoryAsync(s, access, prescription.Id, prescription.Status, status, reason, now);
    }

    private static Task<List<ActiveItem>> ActiveItemsAsync(DbSession s, BranchAccess access, Guid id)
        => s.QueryAsync("SELECT id, medicine_id FROM prescriptions.prescription_items WHERE organization_id = @o AND prescription_id = @p AND NOT is_removed ORDER BY line_no",
            r => new ActiveItem(r.Get<Guid>("id"), r.Get<Guid?>("medicine_id")), ("o", access.Actor.OrganizationId), ("p", id));

    /// <summary>The prescription classes of the medicines as they are now; free-text items have none (US-08-07 edge case).</summary>
    private async Task<List<string>> ClassesAsync(DbSession s, BranchAccess access, List<ActiveItem> items)
        => [.. (await catalog.GetMedicinesAsync(access.Actor.OrganizationId, access.BranchId, [.. items.Select(i => i.MedicineId).OfType<Guid>().Distinct()], s.Transaction, s.Ct)).Values.Select(m => m.PrescriptionClass)];

    private static Error? CheckPatient(PrescriptionRecord prescription, List<string> classes, bool enforce)
        => prescription.PatientId is null && ItemRequirements.NeedsPatient(classes, enforce) ? PrescriptionErrors.PatientRequired : null;

    /// <summary>The error names every checklist entry and item that is not confirmed.</summary>
    private static Error? CheckConfirmations(VerificationInput input, List<ActiveItem> items, bool hasAttachment)
    {
        var confirmed = (input.ItemAcknowledgements ?? []).OfType<ItemAcknowledgement>().Where(a => a.Verified).Select(a => a.ItemId).ToHashSet();
        List<string> missing =
        [
            .. input.ChecklistVersion == VerificationChecklist.CurrentVersion ? [] : new[] { "checklistVersion" },
            .. (input.Checklist ?? new VerificationChecklist(false, false, false)).Missing(hasAttachment).Select(entry => "checklist." + entry),
            .. items.Where(i => !confirmed.Contains(i.Id)).Select(i => $"itemAcknowledgements.{i.Id}"),
        ];
        return missing.Count == 0 ? null
            : PrescriptionErrors.ChecklistIncomplete with { FieldErrors = missing.ToDictionary(m => m, _ => new[] { PrescriptionErrors.ChecklistIncomplete.Code }) };
    }
}
