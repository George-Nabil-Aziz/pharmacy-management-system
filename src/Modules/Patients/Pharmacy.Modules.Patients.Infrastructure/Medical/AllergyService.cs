using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Infrastructure.Consents;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <summary><see cref="ETag"/> is part of the body because allergies are read as a list.</summary>
public sealed record AllergyView(
    Guid Id,
    string SubstanceType,
    Guid? ActiveIngredientId,
    string? IngredientNameEn,
    string? IngredientNameAr,
    string? SubstanceText,
    string? Reaction,
    string Severity,
    string Source,
    string Status,
    string? StatusReason,
    Guid RecordedBy,
    string RecordedByName,
    DateTimeOffset RecordedAt,
    string ETag);

public sealed record PatientAllergies(string AllergyStatus, IReadOnlyList<AllergyView> Items);

public sealed record AllergyStatusView(string AllergyStatus);

/// <summary>
/// Allergies of a patient (US-07-04). Every answer contains medical data, the answers to changes too, so each operation
/// writes the access log first. Settings and catalog names are read outside the transaction to use one connection at a time.
/// </summary>
public sealed class AllergyService(Db db, TimeProvider clock, MedicalAccessLog accessLog, ISettingsReader settings, IActiveIngredientQueries ingredients)
{
    private const string Columns = """
        SELECT id, active_ingredient_id, substance_text, reaction, severity, source, status, status_reason, recorded_by, recorded_by_name, recorded_at, xmin::text AS etag
        FROM patients.patient_allergies WHERE organization_id = @o AND patient_id = @p
        """;

    private static readonly Error NotFound = new("PATIENTS.NOT_FOUND", "The allergy was not found.", ErrorKind.NotFound);
    private static readonly Error ConsentRequired = new("PATIENTS.CONSENT_REQUIRED", "The patient has not agreed to the storage of medical data.", ErrorKind.Unprocessable);
    private static readonly Error IngredientNotFound = new("PATIENTS.INGREDIENT_NOT_FOUND", "The active ingredient was not found.", ErrorKind.Unprocessable);
    private static readonly Error Duplicate = new("PATIENTS.DUPLICATE_ALLERGY", "The patient already has an active allergy to this ingredient.", ErrorKind.Conflict);
    private static readonly Error StatusConflict = new("PATIENTS.ALLERGY_STATUS_CONFLICT", "The patient has active allergies.", ErrorKind.Conflict);

    public async Task<Result<PatientAllergies>> ListAsync(MedicalAccess access, Guid patientId, bool includeInactive, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var organizationId = access.Actor.OrganizationId;

        // Committed before anything is read: without a stored log entry there is no medical data to answer with.
        var logged = await db.TransactAsync(async s =>
        {
            var error = await PatientRecord.ExistsAsync(s, organizationId, patientId)
                ? await accessLog.WriteAsync(s, access, patientId, MedicalAccessLog.AllergyStatus, MedicalAccessLog.Allergies)
                : PatientRecord.NotFound;
            return error is null ? Result.Success() : Result.Failure(error);
        }, ct);
        if (!logged.IsSuccess)
        {
            return Result<PatientAllergies>.Failure(logged.Error!);
        }

        string status;
        List<AllergyView> items;
        await using (var s = await db.OpenAsync(ct))
        {
            status = (await s.ScalarAsync<string>("SELECT allergy_status FROM patients.patients WHERE organization_id = @o AND id = @p", ("o", organizationId), ("p", patientId)))!;
            items = await s.QueryAsync(Columns + " AND (@all OR status = 'Active') ORDER BY recorded_at, id", Map, ("o", organizationId), ("p", patientId), ("all", includeInactive));
        }

        return Result<PatientAllergies>.Success(new PatientAllergies(status, await WithNamesAsync(organizationId, items, ct)));
    }

    public async Task<Result<AllergyView>> AddAsync(MedicalAccess access, Guid patientId, AllergyInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate();
        if (!valid.IsSuccess)
        {
            return Result<AllergyView>.Failure(valid.Error!);
        }

        var (actor, allergy) = (access.Actor, valid.Value!);
        var ingredientExists = allergy.ActiveIngredientId is not { } ingredient || (await ingredients.FindAsync(actor.OrganizationId, [ingredient], ct)).Count > 0;
        return await ChangeAsync(access, patientId, async s =>
        {
            if (!ingredientExists)
            {
                return Result<Guid>.Failure(IngredientNotFound);
            }

            var id = Guid.CreateVersion7();
            var duplicate = await ExecuteUnlessDuplicateAsync(s, """
                INSERT INTO patients.patient_allergies (id, organization_id, patient_id, active_ingredient_id, substance_text, reaction, severity, source,
                    recorded_by, recorded_by_name, recorded_at, updated_by, updated_at)
                VALUES (@id, @o, @p, @ingredient, @text, @reaction, @severity, @source, @u, @name, @now, @u, @now)
                """, ("id", id), ("o", actor.OrganizationId), ("p", patientId), ("ingredient", allergy.ActiveIngredientId), ("text", allergy.SubstanceText), ("reaction", allergy.Reaction),
                ("severity", allergy.Severity), ("source", allergy.Source), ("u", actor.UserId), ("name", actor.FullName), ("now", clock.GetUtcNow()));
            if (duplicate is not null)
            {
                return Result<Guid>.Failure(duplicate);
            }

            string?[] fields = [allergy.ActiveIngredientId is null ? "substanceText" : "activeIngredientId", allergy.Reaction is null ? null : "reaction", "severity", "source"];
            await AuditAsync(s, access, patientId, "PatientAllergy", id, fields.OfType<string>());
            return Result<Guid>.Success(id);
        }, ct);
    }

    public async Task<Result<AllergyView>> UpdateAsync(MedicalAccess access, Guid patientId, Guid allergyId, AllergyDetails input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate();
        if (!valid.IsSuccess)
        {
            return Result<AllergyView>.Failure(valid.Error!);
        }

        return await ChangeAsync(access, patientId, async s =>
        {
            var before = await FindAsync(s, access.Actor, patientId, allergyId);
            if (before is null || before.ETag != ifMatch)
            {
                return Result<Guid>.Failure(before is null ? NotFound : Errors.Concurrency);
            }

            var details = valid.Value!;
            await s.ExecuteAsync("UPDATE patients.patient_allergies SET reaction = @reaction, severity = @severity, source = @source, updated_by = @u, updated_at = @now WHERE organization_id = @o AND id = @id",
                ("reaction", details.Reaction), ("severity", details.Severity), ("source", details.Source), ("u", access.Actor.UserId), ("now", clock.GetUtcNow()),
                ("o", access.Actor.OrganizationId), ("id", allergyId));
            await AuditAsync(s, access, patientId, "PatientAllergy", allergyId, AuditDiff.Of(new AllergyDetails(before.Reaction, before.Severity, before.Source).Fields(), details.Fields()).After.Keys);
            return Result<Guid>.Success(allergyId);
        }, ct);
    }

    public async Task<Result<AllergyView>> SetStatusAsync(MedicalAccess access, Guid patientId, Guid allergyId, AllergyStatusInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var reason = Text.Clean(input.Reason);
        var errors = new List<(string, string)>();
        if (input.Status is not ("Active" or "Inactive" or "EnteredInError")) errors.Add(("status", "PATIENTS.INVALID_ALLERGY_FIELD"));
        if (reason is not { Length: >= 5 and <= 500 }) errors.Add(("reason", "PATIENTS.REASON_REQUIRED"));
        if (errors.Count > 0)
        {
            return Result<AllergyView>.Failure(Errors.Validation([.. errors]));
        }

        return await ChangeAsync(access, patientId, async s =>
        {
            var before = await FindAsync(s, access.Actor, patientId, allergyId);
            if (before is null || before.Status == input.Status)
            {
                return Result<Guid>.Failure(before is null ? NotFound : PatientRecord.StatusUnchanged);
            }

            var duplicate = await ExecuteUnlessDuplicateAsync(s, "UPDATE patients.patient_allergies SET status = @status, status_reason = @reason, updated_by = @u, updated_at = @now WHERE organization_id = @o AND id = @id",
                ("status", input.Status), ("reason", reason), ("u", access.Actor.UserId), ("now", clock.GetUtcNow()), ("o", access.Actor.OrganizationId), ("id", allergyId));
            if (duplicate is not null)
            {
                return Result<Guid>.Failure(duplicate);
            }

            await AuditAsync(s, access, patientId, "PatientAllergy", allergyId, ["status", "statusReason"]);
            return Result<Guid>.Success(allergyId);
        }, ct);
    }

    /// <summary>Sets <c>NoKnownAllergies</c> or <c>Unknown</c> for a patient without active allergies (FR-07-016).</summary>
    public async Task<Result<AllergyStatusView>> SetPatientStatusAsync(MedicalAccess access, Guid patientId, string? status, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (status is not ("NoKnownAllergies" or "Unknown"))
        {
            return Result<AllergyStatusView>.Failure(Errors.Validation(("allergyStatus", "PATIENTS.INVALID_ALLERGY_FIELD")));
        }

        var consentNeeded = await settings.GetAsync(PharmacySettings.RequireConsentForMedicalData, access.Actor.OrganizationId, null, ct);
        return await db.TransactAsync(async s =>
        {
            var patient = await LockForMedicalChangeAsync(s, access.Actor, patientId, consentNeeded);
            if (!patient.IsSuccess || patient.Value!.AllergyStatus == "HasAllergies")
            {
                return Result<AllergyStatusView>.Failure(patient.Error ?? StatusConflict);
            }

            await SaveAllergyStatusAsync(s, access, patientId, patient.Value.AllergyStatus, status);
            var logError = await accessLog.WriteAsync(s, access, patientId, MedicalAccessLog.AllergyStatus);
            return logError is null ? Result<AllergyStatusView>.Success(new AllergyStatusView(status)) : Result<AllergyStatusView>.Failure(logError);
        }, ct);
    }

    /// <summary>
    /// Runs one change of an allergy: checks patient and consent, applies the change, derives the patient's allergy
    /// status, writes the access log for the answer and returns the saved allergy.
    /// </summary>
    private async Task<Result<AllergyView>> ChangeAsync(MedicalAccess access, Guid patientId, Func<DbSession, Task<Result<Guid>>> change, CancellationToken ct)
    {
        var actor = access.Actor;
        var consentNeeded = await settings.GetAsync(PharmacySettings.RequireConsentForMedicalData, actor.OrganizationId, null, ct);
        var result = await db.TransactAsync(async s =>
        {
            var patient = await LockForMedicalChangeAsync(s, actor, patientId, consentNeeded);
            var changed = patient.IsSuccess ? await change(s) : Result<Guid>.Failure(patient.Error!);
            if (!changed.IsSuccess)
            {
                return Result<AllergyView>.Failure(changed.Error!);
            }

            var hasActive = await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM patients.patient_allergies WHERE organization_id = @o AND patient_id = @p AND status = 'Active')",
                ("o", actor.OrganizationId), ("p", patientId));
            var before = patient.Value!.AllergyStatus;
            await SaveAllergyStatusAsync(s, access, patientId, before, hasActive ? "HasAllergies" : before == "HasAllergies" ? "Unknown" : before);

            var saved = await FindAsync(s, actor, patientId, changed.Value);
            var logError = await accessLog.WriteAsync(s, access, patientId, MedicalAccessLog.Allergies);
            return logError is null ? Result<AllergyView>.Success(saved!) : Result<AllergyView>.Failure(logError);
        }, ct);
        return result.IsSuccess ? Result<AllergyView>.Success((await WithNamesAsync(actor.OrganizationId, [result.Value!], ct))[0]) : result;
    }

    private static async Task<Result<PatientRecord>> LockForMedicalChangeAsync(DbSession s, Actor actor, Guid patientId, bool consentNeeded)
    {
        var patient = await PatientRecord.LockForChangeAsync(s, actor.OrganizationId, patientId);
        return patient.IsSuccess && consentNeeded && await ConsentService.EffectiveAsync(s, actor.OrganizationId, patientId, ConsentService.MedicalDataStorage) != "Granted"
            ? Result<PatientRecord>.Failure(ConsentRequired)
            : patient;
    }

    private static async Task SaveAllergyStatusAsync(DbSession s, MedicalAccess access, Guid patientId, string before, string after)
    {
        if (before != after)
        {
            await s.ExecuteAsync("UPDATE patients.patients SET allergy_status = @status WHERE organization_id = @o AND id = @p", ("status", after), ("o", access.Actor.OrganizationId), ("p", patientId));
            await AuditAsync(s, access, patientId, "Patient", patientId, ["allergyStatus"]);
        }
    }

    /// <summary>The audit names the changed fields but never holds medical values (FR-07-020).</summary>
    private static Task AuditAsync(DbSession s, MedicalAccess access, Guid patientId, string entityType, Guid entityId, IEnumerable<string> changedFields)
        => s.AuditAsync(access.Actor, "PATIENTS.MEDICAL_DATA_CHANGED", entityType, entityId, after: new { patientId, changedFields }, branchId: access.BranchId);

    private static async Task<Error?> ExecuteUnlessDuplicateAsync(DbSession s, string sql, params (string, object?)[] parameters)
    {
        try
        {
            await s.ExecuteAsync(sql, parameters);
            return null;
        }
        catch (PostgresException ex) when (ex.ConstraintName == "uq_patient_allergies_active_ingredient")
        {
            return Duplicate;
        }
    }

    private static Task<AllergyView?> FindAsync(DbSession s, Actor actor, Guid patientId, Guid allergyId)
        => s.FirstAsync(Columns + " AND id = @id", Map, ("o", actor.OrganizationId), ("p", patientId), ("id", allergyId));

    private async Task<IReadOnlyList<AllergyView>> WithNamesAsync(Guid organizationId, IReadOnlyList<AllergyView> allergies, CancellationToken ct)
    {
        var names = await ingredients.FindAsync(organizationId, [.. allergies.Select(a => a.ActiveIngredientId).OfType<Guid>().Distinct()], ct);
        return [.. allergies.Select(a => a.ActiveIngredientId is { } id && names.TryGetValue(id, out var name) ? a with { IngredientNameEn = name.NameEn, IngredientNameAr = name.NameAr } : a)];
    }

    private static AllergyView Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<Guid?>("active_ingredient_id") is null ? "FreeText" : "Ingredient", r.Get<Guid?>("active_ingredient_id"),
        null, null, r.Get<string>("substance_text"), r.Get<string>("reaction"), r.Get<string>("severity")!, r.Get<string>("source")!, r.Get<string>("status")!, r.Get<string>("status_reason"),
        r.Get<Guid>("recorded_by"), r.Get<string>("recorded_by_name")!, r.Get<DateTimeOffset>("recorded_at"), r.ETag());
}
