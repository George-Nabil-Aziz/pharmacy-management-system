using System.Globalization;
using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

/// <summary>Demographics of a patient. Medical data is not part of it, so reading it needs no access log (US-07-05-AC3).</summary>
public sealed record PatientView(
    Guid Id,
    string PatientCode,
    string FullName,
    string MobilePhone,
    string? Email,
    string? AddressLine,
    DateOnly? DateOfBirth,
    int? BirthYear,
    string? BirthDatePrecision,
    int? AgeYears,
    string? Gender,
    string Status,
    DateTimeOffset? DeactivatedAt,
    string? DeactivationReason,
    [property: JsonIgnore] string ETag)
{
    /// <summary>Only in the answer to a creation, where it is always <c>Unknown</c>; otherwise it is medical data.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AllergyStatus { get; init; }
}

/// <summary>Patient profiles (US-07-01).</summary>
public sealed class PatientService(Db db, TimeProvider clock)
{
    public async Task<Result<PatientView>> GetAsync(Actor actor, Guid patientId, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await ReadAsync(s, actor, patientId);
    }

    public async Task<Result<PatientView>> CreateAsync(Actor actor, PatientInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate(Today(actor, clock));
        if (!valid.IsSuccess)
        {
            return Result<PatientView>.Failure(valid.Error!);
        }

        return await db.TransactAsync(async s =>
        {
            var id = Guid.CreateVersion7();
            var number = await s.ScalarAsync<int>("""
                INSERT INTO patients.patient_counters (organization_id, last_value) VALUES (@o, 1)
                ON CONFLICT (organization_id) DO UPDATE SET last_value = patient_counters.last_value + 1
                RETURNING last_value
                """, ("o", actor.OrganizationId));
            await SaveAsync(s, """
                INSERT INTO patients.patients (id, organization_id, patient_code, full_name, name_normalized, mobile_phone_e164, email, address_line,
                    date_of_birth, birth_year, gender, created_at, created_by, updated_at, updated_by)
                VALUES (@id, @o, @code, @name, @normalized, @phone, @email, @address, @birth, @year, @gender, @now, @u, @now, @u)
                """, actor, id, valid.Value!, ("code", string.Create(CultureInfo.InvariantCulture, $"PAT-{number:D6}")));
            await AuditAsync(s, actor, id, valid.Value!.Fields().Where(f => f.Value is not null).Select(f => f.Key), created: true);
            var created = await ReadAsync(s, actor, id);
            return Result<PatientView>.Success(created.Value! with { AllergyStatus = "Unknown" });
        }, ct);
    }

    public async Task<Result<PatientView>> UpdateAsync(Actor actor, Guid patientId, PatientInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(input);
        var valid = input.Validate(Today(actor, clock));
        if (!valid.IsSuccess)
        {
            return Result<PatientView>.Failure(valid.Error!);
        }

        return await db.TransactAsync(async s =>
        {
            var patient = await PatientRecord.LockForChangeAsync(s, actor.OrganizationId, patientId, allowInactive: true);
            if (!patient.IsSuccess)
            {
                return Result<PatientView>.Failure(patient.Error!);
            }

            var before = (await ReadAsync(s, actor, patientId)).Value!;
            if (before.ETag != ifMatch)
            {
                return Result<PatientView>.Failure(Errors.Concurrency);
            }

            await SaveAsync(s, """
                UPDATE patients.patients SET full_name = @name, name_normalized = @normalized, mobile_phone_e164 = @phone, email = @email, address_line = @address,
                    date_of_birth = @birth, birth_year = @year, gender = @gender, updated_at = @now, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, actor, patientId, valid.Value!);
            var old = new PatientProfile(before.FullName, before.MobilePhone, before.Email, before.AddressLine, BirthDate.FromStored(before.DateOfBirth, before.BirthYear), before.Gender);
            await AuditAsync(s, actor, patientId, AuditDiff.Of(old.Fields(), valid.Value!.Fields()).After.Keys);
            return await ReadAsync(s, actor, patientId);
        }, ct);
    }

    public Task<Result<PatientView>> DeactivateAsync(Actor actor, Guid patientId, string? reason, CancellationToken ct)
        => Text.Clean(reason) is { Length: >= 5 and <= 500 } clean
            ? SetStatusAsync(actor, patientId, "Inactive", clean, ct)
            : Task.FromResult(Result<PatientView>.Failure(Errors.Validation(("reason", "PATIENTS.REASON_REQUIRED"))));

    public Task<Result<PatientView>> ReactivateAsync(Actor actor, Guid patientId, CancellationToken ct)
        => SetStatusAsync(actor, patientId, "Active", null, ct);

    /// <summary>The business date in the time zone of the user's branch.</summary>
    internal static DateOnly Today(Actor actor, TimeProvider clock)
        => new BusinessCalendar(clock).BusinessDateNow(actor.Branches.FirstOrDefault(b => b.IsDefault)?.TimeZone ?? "Africa/Cairo");

    private Task<Result<PatientView>> SetStatusAsync(Actor actor, Guid patientId, string status, string? reason, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var patient = await PatientRecord.LockForChangeAsync(s, actor.OrganizationId, patientId, allowInactive: true);
            if (!patient.IsSuccess || patient.Value!.Status == status)
            {
                return Result<PatientView>.Failure(patient.Error ?? PatientRecord.StatusUnchanged);
            }

            await s.ExecuteAsync("""
                UPDATE patients.patients SET status = @status, deactivated_at = @at, deactivation_reason = @reason, updated_at = @now, updated_by = @u
                WHERE organization_id = @o AND id = @id
                """, ("status", status), ("at", reason is null ? null : clock.GetUtcNow()), ("reason", reason), ("now", clock.GetUtcNow()),
                ("u", actor.UserId), ("o", actor.OrganizationId), ("id", patientId));
            await s.AuditAsync(actor, "PATIENTS.PROFILE_CHANGED", "Patient", patientId, new { status = patient.Value.Status }, new { status });
            return await ReadAsync(s, actor, patientId);
        }, ct);

    /// <summary>The audit names the changed fields but never holds their values (US-07-01-AC5).</summary>
    private static Task AuditAsync(DbSession s, Actor actor, Guid patientId, IEnumerable<string> changedFields, bool created = false)
        => s.AuditAsync(actor, "PATIENTS.PROFILE_CHANGED", "Patient", patientId, after: new { created, changedFields });

    private Task<int> SaveAsync(DbSession s, string sql, Actor actor, Guid id, PatientProfile p, params (string, object?)[] more)
        => s.ExecuteAsync(sql, [("id", id), ("o", actor.OrganizationId), ("name", p.FullName), ("normalized", SearchText.Normalize(p.FullName)), ("phone", p.MobilePhone),
            ("email", p.Email), ("address", p.AddressLine), ("birth", p.Birth?.Date), ("year", p.Birth?.Year), ("gender", p.Gender),
            ("now", clock.GetUtcNow()), ("u", actor.UserId), .. more]);

    private async Task<Result<PatientView>> ReadAsync(DbSession s, Actor actor, Guid patientId)
    {
        var today = Today(actor, clock);
        var patient = await s.FirstAsync("""
            SELECT id, patient_code, full_name, mobile_phone_e164, email, address_line, date_of_birth, birth_year, gender, status, deactivated_at, deactivation_reason, xmin::text AS etag
            FROM patients.patients WHERE organization_id = @o AND id = @id
            """, r => Map(r, today), ("o", actor.OrganizationId), ("id", patientId));
        return patient is null ? Result<PatientView>.Failure(PatientRecord.NotFound) : Result<PatientView>.Success(patient);
    }

    private static PatientView Map(NpgsqlDataReader r, DateOnly today)
    {
        var birth = BirthDate.FromStored(r.Get<DateOnly?>("date_of_birth"), r.Get<short?>("birth_year"));
        return new PatientView(r.Get<Guid>("id"), r.Get<string>("patient_code")!, r.Get<string>("full_name")!, r.Get<string>("mobile_phone_e164")!, r.Get<string>("email"),
            r.Get<string>("address_line"), birth?.Date, birth?.Year, birth?.Precision, birth?.AgeOn(today), r.Get<string>("gender"), r.Get<string>("status")!,
            r.Get<DateTimeOffset?>("deactivated_at"), r.Get<string>("deactivation_reason"), r.ETag());
    }
}
