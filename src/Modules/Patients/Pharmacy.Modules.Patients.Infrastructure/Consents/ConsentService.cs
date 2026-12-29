using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Patients.Infrastructure.Consents;

public sealed record ConsentInput(string? Purpose, string? Status, string? Method, string? Note);

public sealed record ConsentEvent(Guid Id, string Purpose, string Status, string Method, string? Note, Guid? BranchId, Guid RecordedBy, string RecordedByName, DateTimeOffset RecordedAt);

/// <param name="Effective">Latest status per purpose; null when the patient was never asked.</param>
/// <param name="Items">Every event, oldest first.</param>
public sealed record ConsentHistory(IReadOnlyDictionary<string, string?> Effective, IReadOnlyList<ConsentEvent> Items);

/// <summary>Consent events of a patient (US-07-03). Events are only added; a withdrawal is a new event.</summary>
public sealed class ConsentService(Db db, TimeProvider clock) : IPatientConsents
{
    internal const string MedicalDataStorage = "MedicalDataStorage";
    private const string Notifications = "Notifications";
    internal static readonly string[] Purposes = [MedicalDataStorage, Notifications];
    private const string Columns = "SELECT id, purpose, status, method, note, branch_id, recorded_by, recorded_by_name, recorded_at FROM patients.patient_consents WHERE organization_id = @o AND patient_id = @p";

    private static readonly Error Unchanged = new("PATIENTS.CONSENT_STATE_UNCHANGED", "The consent already has this status.", ErrorKind.Conflict);

    public async Task<Result<ConsentHistory>> ListAsync(Actor actor, Guid patientId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        if (await PatientRecord.ResolveAsync(s, actor.OrganizationId, patientId) is not { } person)
        {
            return Result<ConsentHistory>.Failure(PatientRecord.NotFound);
        }

        var events = await s.QueryAsync(Columns + " ORDER BY seq", Map, ("o", actor.OrganizationId), ("p", person));
        string? Latest(string purpose) => events.LastOrDefault(e => e.Purpose == purpose)?.Status;
        return Result<ConsentHistory>.Success(new ConsentHistory(
            new Dictionary<string, string?> { [MedicalDataStorage] = Latest(MedicalDataStorage), [Notifications] = Latest(Notifications) }, events));
    }

    public async Task<Result<ConsentEvent>> RecordAsync(Actor actor, Guid? branchId, Guid patientId, ConsentInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var note = Text.Clean(input.Note);
        var errors = new List<(string, string)>();
        if (input.Purpose is not (MedicalDataStorage or Notifications)) errors.Add(("purpose", "COMMON.VALUE_INVALID"));
        if (input.Status is not ("Granted" or "Withdrawn")) errors.Add(("status", "COMMON.VALUE_INVALID"));
        if (input.Method is not ("Verbal" or "Written" or "Electronic")) errors.Add(("method", "COMMON.VALUE_INVALID"));
        if (note?.Length > 500) errors.Add(("note", "COMMON.TOO_LONG"));
        if (errors.Count > 0)
        {
            return Result<ConsentEvent>.Failure(Errors.Validation([.. errors]));
        }

        return await db.TransactAsync(async s =>
        {
            var patient = await PatientRecord.LockForChangeAsync(s, actor.OrganizationId, patientId);
            if (!patient.IsSuccess)
            {
                return Result<ConsentEvent>.Failure(patient.Error!);
            }

            if (await EffectiveAsync(s, actor.OrganizationId, patientId, input.Purpose!) == input.Status)
            {
                return Result<ConsentEvent>.Failure(Unchanged);
            }

            var consent = new ConsentEvent(Guid.CreateVersion7(), input.Purpose!, input.Status!, input.Method!, note, branchId, actor.UserId, actor.FullName, clock.GetUtcNow());
            await s.ExecuteAsync("""
                INSERT INTO patients.patient_consents (id, organization_id, patient_id, purpose, status, method, note, branch_id, recorded_by, recorded_by_name, recorded_at)
                VALUES (@id, @o, @p, @purpose, @status, @method, @note, @branch, @by, @byName, @at)
                """, ("id", consent.Id), ("o", actor.OrganizationId), ("p", patientId), ("purpose", consent.Purpose), ("status", consent.Status), ("method", consent.Method),
                ("note", note), ("branch", branchId), ("by", actor.UserId), ("byName", actor.FullName), ("at", consent.RecordedAt));
            await s.AuditAsync(actor, "PATIENTS.CONSENT_CHANGED", "Patient", patientId, after: new { consent.Purpose, consent.Status, consent.Method }, branchId: branchId);
            return Result<ConsentEvent>.Success(consent);
        }, ct);
    }

    public async Task<string?> GetNotificationConsentAsync(Guid organizationId, Guid patientId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await PatientRecord.ResolveAsync(s, organizationId, patientId) is { } person ? await EffectiveAsync(s, organizationId, person, Notifications) : null;
    }

    internal static Task<string?> EffectiveAsync(DbSession s, Guid organizationId, Guid patientId, string purpose)
        => s.ScalarAsync<string>("SELECT status FROM patients.patient_consents WHERE organization_id = @o AND patient_id = @p AND purpose = @purpose ORDER BY seq DESC LIMIT 1",
            ("o", organizationId), ("p", patientId), ("purpose", purpose));

    private static ConsentEvent Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<string>("purpose")!, r.Get<string>("status")!, r.Get<string>("method")!, r.Get<string>("note"),
        r.Get<Guid?>("branch_id"), r.Get<Guid>("recorded_by"), r.Get<string>("recorded_by_name")!, r.Get<DateTimeOffset>("recorded_at"));
}
