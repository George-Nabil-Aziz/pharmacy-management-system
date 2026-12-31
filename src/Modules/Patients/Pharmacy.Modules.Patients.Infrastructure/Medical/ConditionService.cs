using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Domain;
using Pharmacy.Modules.Patients.Infrastructure.Profiles;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <summary>A chronic condition as the patient tells it (FR-07-027).</summary>
public sealed record ConditionInput(string? Name, string? Code, string? CodeSystem, int? OnsetYear)
{
    internal ConditionInput Cleaned() => new(Text.Clean(Name), Text.Clean(Code), Text.Clean(CodeSystem), OnsetYear);

    /// <summary>Null when every field of the cleaned input is valid.</summary>
    internal Error? Check(int? birthYear, int currentYear)
    {
        const string code = "PATIENTS.INVALID_CONDITION";
        var errors = new List<(string, string)>();
        if (Name is not { Length: <= 200 }) errors.Add(("name", code));
        if (!ConditionRules.IsCode(Code, CodeSystem)) errors.Add((Code is null or { Length: > 20 } ? "code" : "codeSystem", code));
        if (!ConditionRules.IsOnsetYear(OnsetYear, birthYear, currentYear)) errors.Add(("onsetYear", code));
        return errors.Count > 0 ? Errors.Validation([.. errors]) : null;
    }

    internal IReadOnlyDictionary<string, object?> Fields() => new Dictionary<string, object?> { ["name"] = Name, ["code"] = Code, ["codeSystem"] = CodeSystem, ["onsetYear"] = OnsetYear };
}

public sealed record ConditionStatusInput(string? Status, string? Reason);

/// <summary><see cref="ETag"/> is part of the body because conditions are read as a list.</summary>
public sealed record ConditionView(
    Guid Id, string Name, string? Code, string? CodeSystem, int? OnsetYear, string Status, string? StatusReason, Guid RecordedBy, string RecordedByName, DateTimeOffset RecordedAt, string ETag);

public sealed record PatientConditions(IReadOnlyList<ConditionView> Items);

/// <summary>Chronic conditions of a patient (US-07-08). Every one was entered by a user; the system never adds or suggests one.</summary>
public sealed class ConditionService(MedicalRecords records, TimeProvider clock)
{
    private const string Columns = """
        SELECT id, name, code, code_system, onset_year, status, status_reason, recorded_by, recorded_by_name, recorded_at, xmin::text AS etag
        FROM patients.patient_conditions WHERE organization_id = @o AND patient_id = @p
        """;

    private static readonly Error NotFound = new("PATIENTS.NOT_FOUND", "The condition was not found.", ErrorKind.NotFound);

    /// <summary>All of them, with the resolved ones and the mistakes: each shows its status.</summary>
    public Task<Result<PatientConditions>> ListAsync(MedicalAccess access, Guid patientId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        return records.ReadAsync(access, patientId, [MedicalAccessLog.Conditions], (s, person) => ReadAsync(s, access.Actor.OrganizationId, person), ct);
    }

    internal static async Task<PatientConditions> ReadAsync(DbSession s, Guid organizationId, Guid patientId)
        => new(await s.QueryAsync(Columns + " ORDER BY status <> 'Active', recorded_at, id", Map, ("o", organizationId), ("p", patientId)));

    public async Task<Result<ConditionView>> AddAsync(MedicalAccess access, Guid patientId, ConditionInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var (actor, condition) = (access.Actor, input.Cleaned());
        return await SaveAsync(access, patientId, condition, async s =>
        {
            var id = Guid.CreateVersion7();
            await s.ExecuteAsync("""
                INSERT INTO patients.patient_conditions (id, organization_id, patient_id, name, code, code_system, onset_year, recorded_by, recorded_by_name, recorded_at, updated_by, updated_at)
                VALUES (@id, @o, @p, @name, @code, @system, @year, @u, @by, @now, @u, @now)
                """, ("id", id), ("o", actor.OrganizationId), ("p", patientId), ("name", condition.Name), ("code", condition.Code), ("system", condition.CodeSystem), ("year", condition.OnsetYear),
                ("u", actor.UserId), ("by", actor.FullName), ("now", clock.GetUtcNow()));
            await AuditAsync(s, access, patientId, id, condition.Fields().Where(f => f.Value is not null).Select(f => f.Key));
            return Result<Guid>.Success(id);
        }, ct);
    }

    public async Task<Result<ConditionView>> UpdateAsync(MedicalAccess access, Guid patientId, Guid conditionId, ConditionInput input, string ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var condition = input.Cleaned();
        return await SaveAsync(access, patientId, condition, async s =>
        {
            var before = await FindAsync(s, access, patientId, conditionId);
            if (before is null || before.ETag != ifMatch)
            {
                return Result<Guid>.Failure(before is null ? NotFound : Errors.Concurrency);
            }

            await s.ExecuteAsync("UPDATE patients.patient_conditions SET name = @name, code = @code, code_system = @system, onset_year = @year, updated_by = @u, updated_at = @now WHERE organization_id = @o AND id = @id",
                ("name", condition.Name), ("code", condition.Code), ("system", condition.CodeSystem), ("year", condition.OnsetYear), ("u", access.Actor.UserId), ("now", clock.GetUtcNow()),
                ("o", access.Actor.OrganizationId), ("id", conditionId));
            await AuditAsync(s, access, patientId, conditionId, AuditDiff.Of(new ConditionInput(before.Name, before.Code, before.CodeSystem, before.OnsetYear).Fields(), condition.Fields()).After.Keys);
            return Result<Guid>.Success(conditionId);
        }, ct);
    }

    public async Task<Result<ConditionView>> SetStatusAsync(MedicalAccess access, Guid patientId, Guid conditionId, ConditionStatusInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var reason = MedicalRecords.Reason(input.Reason);
        var errors = new List<(string, string)>();
        if (input.Status is not ("Active" or "Resolved" or "EnteredInError")) errors.Add(("status", "PATIENTS.INVALID_CONDITION"));
        if (reason is null) errors.Add(("reason", "PATIENTS.REASON_REQUIRED"));
        if (errors.Count > 0)
        {
            return Result<ConditionView>.Failure(Errors.Validation([.. errors]));
        }

        return await ChangeAsync(access, patientId, async (s, _) =>
        {
            var before = await FindAsync(s, access, patientId, conditionId);
            if (before is null || before.Status == input.Status)
            {
                return Result<Guid>.Failure(before is null ? NotFound : PatientRecord.StatusUnchanged);
            }

            await s.ExecuteAsync("UPDATE patients.patient_conditions SET status = @status, status_reason = @reason, updated_by = @u, updated_at = @now WHERE organization_id = @o AND id = @id",
                ("status", input.Status), ("reason", reason), ("u", access.Actor.UserId), ("now", clock.GetUtcNow()), ("o", access.Actor.OrganizationId), ("id", conditionId));
            await AuditAsync(s, access, patientId, conditionId, ["status", "statusReason"]);
            return Result<Guid>.Success(conditionId);
        }, ct);
    }

    /// <summary>The year of birth is known only inside the transaction, so all fields are checked there and reported together.</summary>
    private Task<Result<ConditionView>> SaveAsync(MedicalAccess access, Guid patientId, ConditionInput condition, Func<DbSession, Task<Result<Guid>>> save, CancellationToken ct)
        => ChangeAsync(access, patientId, async (s, patient) => condition.Check(patient.BirthYear, PatientService.Today(access.Actor, clock).Year) is { } invalid ? Result<Guid>.Failure(invalid) : await save(s), ct);

    private Task<Result<ConditionView>> ChangeAsync(MedicalAccess access, Guid patientId, Func<DbSession, PatientRecord, Task<Result<Guid>>> change, CancellationToken ct)
        => records.ChangeAsync(access, patientId, MedicalAccessLog.Conditions, async (s, patient) =>
        {
            var changed = await change(s, patient);
            return changed.IsSuccess ? Result<ConditionView>.Success((await FindAsync(s, access, patientId, changed.Value))!) : Result<ConditionView>.Failure(changed.Error!);
        }, ct);

    private static Task AuditAsync(DbSession s, MedicalAccess access, Guid patientId, Guid id, IEnumerable<string> fields) => MedicalRecords.AuditAsync(s, access, patientId, "PatientCondition", id, fields);

    private static Task<ConditionView?> FindAsync(DbSession s, MedicalAccess access, Guid patientId, Guid id)
        => s.FirstAsync(Columns + " AND id = @id", Map, ("o", access.Actor.OrganizationId), ("p", patientId), ("id", id));

    private static ConditionView Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<string>("name")!, r.Get<string>("code"), r.Get<string>("code_system"), r.Get<short?>("onset_year"), r.Get<string>("status")!,
        r.Get<string>("status_reason"), r.Get<Guid>("recorded_by"), r.Get<string>("recorded_by_name")!, r.Get<DateTimeOffset>("recorded_at"), r.ETag());
}
