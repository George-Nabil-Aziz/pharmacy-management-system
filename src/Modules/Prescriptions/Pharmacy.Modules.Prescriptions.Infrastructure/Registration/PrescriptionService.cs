using System.Text.Json.Nodes;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;
using Pharmacy.Modules.Prescriptions.Infrastructure.Prescribers;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Registration;

/// <summary>Registers prescriptions and edits their header (US-08-03).</summary>
public sealed class PrescriptionService(
    Db db, TimeProvider clock, ISettingsReader settings, IDocumentNumbers numbers, IPatientDirectory patients, PrescriberService prescribers, PrescriptionItemService items, PrescriptionReader reader, PrescriptionChanges changes)
{
    private sealed record Created(Guid Id);

    public async Task<Result<PrescriptionView>> CreateAsync(BranchAccess access, PrescriptionInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate();
        if (!valid.IsSuccess)
        {
            return Result<PrescriptionView>.Failure(valid.Error!);
        }

        if (valid.Value!.RefillsAllowed > 0 && !await RefillsAllowedAsync(access, ct))
        {
            return Result<PrescriptionView>.Failure(PrescriptionErrors.RefillsDisabled);
        }

        var validityDays = await settings.GetAsync(PharmacySettings.PrescriptionValidityDays, access.Actor.OrganizationId, access.BranchId, ct);

        // Only the id is stored for a retry with the same key: the prescription itself is read again, with its access log entry.
        var created = await db.TransactOnceAsync(request, async s =>
        {
            var id = Guid.CreateVersion7();
            var error = await InsertAsync(s, access, id, valid.Value!, validityDays);
            return error is null ? Result<Created>.Success(new Created(id)) : Result<Created>.Failure(error);
        }, ct);
        return created.IsSuccess ? await reader.GetAsync(access, created.Value!.Id, ct) : Result<PrescriptionView>.Failure(created.Error!);
    }

    public async Task<Result<PrescriptionView>> UpdateAsync(BranchAccess access, Guid id, JsonObject body, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var mayRefill = await RefillsAllowedAsync(access, ct);
        return await changes.EditAsync(access, id, ifMatch, async (s, prescription) =>
        {
            var patched = PatchBody.Apply(prescription.Header(), body);
            if (!patched.IsSuccess)
            {
                return patched.Error;
            }

            var header = patched.Value! with { Notes = Text.Clean(patched.Value.Notes), RefillsAllowed = patched.Value.RefillsAllowed ?? 0 };
            if (header.PatientId != prescription.PatientId && prescription.PatientId is { } stored
                && (await patients.FindAsync(access.Actor.OrganizationId, [stored], s.Transaction, s.Ct)).GetValueOrDefault(stored)?.Id == header.PatientId)
            {
                header = header with { PatientId = stored }; // the same person under the id that remained after a merge: nothing changes
            }

            var errors = new FieldErrors();
            header.Check(errors);
            if (errors.ToError() is { } invalid)
            {
                return invalid;
            }

            var date = header.PrescriptionDate!.Value;
            var error = access.CheckDate(clock, date, prescription.ValidityDays)
                ?? (header.RefillsAllowed > prescription.RefillsAllowed && !mayRefill ? PrescriptionErrors.RefillsDisabled : null)
                ?? (header.PatientId == prescription.PatientId ? null : await CheckPatientAsync(s, access.Actor, header.PatientId));
            if (error is not null)
            {
                return error;
            }

            if (header.PrescriberId != prescription.PrescriberId)
            {
                var prescriber = await PrescriberService.FindAsync(s, access.Actor, header.PrescriberId!.Value);
                if (prescriber is not { IsActive: true })
                {
                    return PrescriptionErrors.PrescriberInvalid;
                }

                await s.ExecuteAsync("UPDATE prescriptions.prescriptions SET prescriber_id = @p, prescriber_name_snapshot = @name, prescriber_license_snapshot = @license WHERE organization_id = @o AND id = @id",
                    ("p", prescriber.Id), ("name", prescriber.FullName), ("license", prescriber.LicenseNumber), ("o", access.Actor.OrganizationId), ("id", id));
            }

            await s.ExecuteAsync("UPDATE prescriptions.prescriptions SET patient_id = @patient, prescription_date = @date, expires_on = @expires, notes = @notes, refills_allowed = @refills WHERE organization_id = @o AND id = @id",
                ("patient", header.PatientId), ("date", date), ("expires", Validity.ExpiresOn(date, prescription.ValidityDays)), ("notes", header.Notes), ("refills", header.RefillsAllowed),
                ("o", access.Actor.OrganizationId), ("id", id));
            await prescription.MarkEditedAsync(s, access, clock.GetUtcNow());
            await PrescriptionChanges.AuditAsync(s, access, id, AuditDiff.Of(prescription.Header().Fields(), header.Fields()).After.Keys);
            return null;
        }, ct);
    }

    private Task<bool> RefillsAllowedAsync(BranchAccess access, CancellationToken ct) => settings.GetAsync(PharmacySettings.AllowPrescriptionRefills, access.Actor.OrganizationId, access.BranchId, ct);

    private async Task<Error?> InsertAsync(DbSession s, BranchAccess access, Guid id, PrescriptionInput input, int validityDays)
    {
        var actor = access.Actor;
        var date = input.PrescriptionDate!.Value;
        var error = access.CheckDate(clock, date, validityDays) ?? await CheckPatientAsync(s, actor, input.PatientId);
        if (error is not null)
        {
            return error;
        }

        var prescriber = input.Prescriber is not null ? await prescribers.InsertAsync(s, actor, input.Prescriber) : await PrescriberService.FindAsync(s, actor, input.PrescriberId!.Value);
        if (prescriber is not { IsActive: true })
        {
            return PrescriptionErrors.PrescriberInvalid;
        }

        var now = clock.GetUtcNow();
        await s.ExecuteAsync("""
            INSERT INTO prescriptions.prescriptions (id, organization_id, branch_id, number, patient_id, prescriber_id, prescriber_name_snapshot, prescriber_license_snapshot,
                prescription_date, validity_days, expires_on, notes, refills_allowed, created_at, created_by, updated_at, updated_by)
            VALUES (@id, @o, @b, @number, @patient, @prescriber, @name, @license, @date, @days, @expires, @notes, @refills, @now, @u, @now, @u)
            """, ("id", id), ("o", actor.OrganizationId), ("b", access.BranchId), ("patient", input.PatientId), ("prescriber", prescriber.Id), ("name", prescriber.FullName),
            ("license", prescriber.LicenseNumber), ("date", date), ("days", validityDays), ("expires", Validity.ExpiresOn(date, validityDays)), ("notes", input.Notes), ("refills", input.RefillsAllowed ?? 0), ("now", now), ("u", actor.UserId),
            ("number", await numbers.NextAsync(s.Transaction!, actor.OrganizationId, access.BranchId, access.Branch.Code, "RX", access.Today(clock).Year, s.Ct)));
        await PrescriptionRecord.AddHistoryAsync(s, access, id, null, PrescriptionStatus.Draft, null, now);
        await s.AuditAsync(actor, "PRESCRIPTIONS.CREATED", "Prescription", id, after: new { prescriberId = prescriber.Id, itemCount = input.Items!.Count }, branchId: access.BranchId);
        return await items.InsertAsync(s, access, id, input.Items!, i => $"items[{i}].medicineId");
    }

    private async Task<Error?> CheckPatientAsync(DbSession s, Actor actor, Guid? patientId)
        => patientId is not { } id || await patients.LockActiveAsync(s.Transaction!, actor.OrganizationId, id, s.Ct)
            ? null
            : PrescriptionErrors.PatientInvalid;
}
