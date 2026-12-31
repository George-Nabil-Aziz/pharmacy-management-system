using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Domain;
using Pharmacy.Modules.Patients.Infrastructure.Consents;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

/// <param name="SourcePatientId">The record that is given up.</param>
public sealed record MergeInput(Guid? SourcePatientId, string? Reason);

/// <summary>Nothing about allergies or conditions, not even their number: the user may not be allowed to see medical data.</summary>
public sealed record MergedPatient(Guid Id, string PatientCode, Guid SourcePatientId, string SourcePatientCode, DateTimeOffset MergedAt);

/// <summary>
/// Joins two records of one person (US-07-15, FR-07-036). What this module holds about the source moves to the target. Sales and
/// prescriptions keep their link to the source; every reader asks for the documents of all records of the person
/// (<see cref="PatientRecord.RecordsOfAsync"/>). It cannot be undone (OD-07-07).
/// </summary>
public sealed class PatientMerge(Db db, TimeProvider clock)
{
    private const string DuplicateAllergy = "Duplicate after merge";

    private static readonly Error NotAllowed = new("PATIENTS.MERGE_NOT_ALLOWED", "One of the patients was merged or anonymized already.", ErrorKind.Conflict);

    /// <summary>What moves, with its name in the audit entry.</summary>
    private static readonly (string Name, string Table)[] Moved =
    [
        ("allergies", "patients.patient_allergies"), ("conditions", "patients.patient_conditions"), ("notes", "patients.patient_notes"), ("consents", "patients.patient_consents"),
        ("acknowledgements", "patients.allergy_alert_acknowledgements"),
    ];

    private sealed record Person(Guid Id, string Code, string Status, string AllergyStatus, IReadOnlyDictionary<string, object?> Fields);

    public async Task<Result<MergedPatient>> MergeAsync(Actor actor, Guid? branchId, Guid targetId, MergeInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var reason = Text.Clean(input.Reason);
        var errors = new List<(string, string)>();
        if (input.SourcePatientId is null) errors.Add(("sourcePatientId", "COMMON.REQUIRED"));
        if (input.SourcePatientId == targetId) errors.Add(("sourcePatientId", "PATIENTS.MERGE_SAME_PATIENT"));
        if (reason is not { Length: >= 5 and <= 500 }) errors.Add(("reason", "PATIENTS.REASON_REQUIRED"));
        if (errors.Count > 0)
        {
            return Result<MergedPatient>.Failure(Errors.Validation([.. errors]));
        }

        var sourceId = input.SourcePatientId!.Value;
        return await db.TransactOnceAsync(request, async s =>
        {
            var (o, now) = (actor.OrganizationId, clock.GetUtcNow());

            // In the order of the ids, so that merges of the same patients wait for each other, whatever their direction. The second of them
            // sees the new status. FOR UPDATE also waits for a sale or a prescription that is being written with one of them, and holds back
            // new ones, which are then refused with the patient who remains. Records merged earlier are locked too, because they move along.
            var people = await s.QueryAsync("""
                SELECT id, patient_code, status, allergy_status, full_name, mobile_phone_e164, email, address_line, date_of_birth, birth_year, gender, national_id_last4 FROM patients.patients
                WHERE organization_id = @o AND (id IN (@target, @source) OR merged_into_patient_id = @source) ORDER BY id FOR UPDATE
                """, r => new Person(r.Get<Guid>("id"), r.Get<string>("patient_code")!, r.Get<string>("status")!, r.Get<string>("allergy_status")!, new Dictionary<string, object?>
                {
                    ["fullName"] = r.Get<string>("full_name"), ["mobilePhone"] = r.Get<string>("mobile_phone_e164"), ["email"] = r.Get<string>("email"), ["addressLine"] = r.Get<string>("address_line"),
                    ["dateOfBirth"] = r.Get<DateOnly?>("date_of_birth"), ["birthYear"] = r.Get<short?>("birth_year"), ["gender"] = r.Get<string>("gender"), ["nationalId"] = r.Get<string>("national_id_last4"),
                }), ("o", o), ("target", targetId), ("source", sourceId));
            if (people.Find(p => p.Id == targetId) is not { } target || people.Find(p => p.Id == sourceId) is not { } source)
            {
                return Result<MergedPatient>.Failure(PatientRecord.NotFound);
            }

            if (target.Status is not ("Active" or "Inactive") || source.Status is not ("Active" or "Inactive"))
            {
                return Result<MergedPatient>.Failure(NotAllowed);
            }

            var consents = new Dictionary<string, string?>();
            foreach (var purpose in ConsentService.Purposes)
            {
                var (ofTarget, ofSource) = (await ConsentService.EffectiveAsync(s, o, targetId, purpose), await ConsentService.EffectiveAsync(s, o, sourceId, purpose));
                if (ofTarget != ofSource)
                {
                    consents[purpose] = MergeRules.Consent(ofTarget, ofSource);
                }
            }

            await s.ExecuteAsync("""
                UPDATE patients.patients SET status = 'Merged', merged_into_patient_id = @target, merged_at = @now, merged_by = @u, merge_reason = @reason, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @source;
                UPDATE patients.patients SET merged_into_patient_id = @target WHERE organization_id = @o AND merged_into_patient_id = @source
                """, ("target", targetId), ("source", sourceId), ("now", now), ("u", actor.UserId), ("reason", reason), ("o", o));

            // Of two active allergies to one ingredient the more serious one stays, so that no alert gets weaker; of equal ones that of the target.
            var duplicates = await s.ExecuteAsync("""
                UPDATE patients.patient_allergies a SET status = 'Inactive', status_reason = @reason, updated_by = @u, updated_at = @now
                FROM (SELECT id, row_number() OVER (PARTITION BY active_ingredient_id
                          ORDER BY CASE severity WHEN 'Severe' THEN 1 WHEN 'Mild' THEN 3 ELSE 2 END, reaction IS NULL, patient_id <> @target) AS place
                      FROM patients.patient_allergies WHERE organization_id = @o AND patient_id IN (@target, @source) AND status = 'Active' AND active_ingredient_id IS NOT NULL) d
                WHERE a.organization_id = @o AND a.id = d.id AND d.place > 1
                """, ("reason", DuplicateAllergy), ("u", actor.UserId), ("now", now), ("target", targetId), ("source", sourceId), ("o", o));

            var moved = new Dictionary<string, int>();
            foreach (var (name, table) in Moved)
            {
                moved[name] = await s.ExecuteAsync($"UPDATE {table} SET patient_id = @target, merged_from_patient_id = COALESCE(merged_from_patient_id, patient_id) WHERE organization_id = @o AND patient_id = @source",
                    ("target", targetId), ("source", sourceId), ("o", o));
            }

            // The newest event of a purpose counts, and after the move it may be the wrong one.
            foreach (var (purpose, status) in consents)
            {
                await s.ExecuteAsync("""
                    INSERT INTO patients.patient_consents (id, organization_id, patient_id, purpose, status, method, branch_id, recorded_by, recorded_by_name, recorded_at)
                    VALUES (@id, @o, @target, @purpose, @status, 'SystemMerge', @branch, @u, @name, @now)
                    """, ("id", Guid.CreateVersion7()), ("o", o), ("target", targetId), ("purpose", purpose), ("status", status), ("branch", branchId), ("u", actor.UserId), ("name", actor.FullName), ("now", now));
            }

            var hasActive = await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM patients.patient_allergies WHERE organization_id = @o AND patient_id = @target AND status = 'Active')", ("o", o), ("target", targetId));
            await s.ExecuteAsync("UPDATE patients.patients SET allergy_status = @status, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @target",
                ("status", MergeRules.AllergyStatus(target.AllergyStatus, source.AllergyStatus, hasActive)), ("now", now), ("u", actor.UserId), ("o", o), ("target", targetId));

            // Names of fields only. The reason is not here but in the record, where an anonymization can clear it: the audit log keeps everything.
            await s.AuditAsync(actor, "PATIENTS.MERGED", "Patient", targetId, after: new
            {
                sourcePatientId = sourceId, moved, duplicateAllergies = duplicates, consents, differingFields = target.Fields.Where(f => !Equals(f.Value, source.Fields[f.Key])).Select(f => f.Key),
            }, branchId: branchId);
            return Result<MergedPatient>.Success(new MergedPatient(targetId, target.Code, sourceId, source.Code, now));
        }, ct);
    }
}
