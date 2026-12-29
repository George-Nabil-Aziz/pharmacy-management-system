using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <param name="Types">Separated by commas; all of them when it is empty.</param>
public sealed record TimelineQuery(string? Types, string? Cursor, int? Limit);

/// <summary>One event. It says what happened and where to read more, never which allergy, condition or medicine.</summary>
/// <param name="Reference">The number of a document, the code of a merged record or the purpose of a consent.</param>
/// <param name="LinkTarget">What <paramref name="LinkId"/> is: <c>Sale</c>, <c>Prescription</c>, or a part of the patient: <c>Profile</c>, <c>Consents</c>, <c>Allergies</c>, <c>Conditions</c>, <c>Notes</c>.</param>
/// <param name="MergedFrom">The code of the record it was written with, when that one was merged into this patient.</param>
public sealed record TimelineItem(
    Guid Id, string Type, DateTimeOffset OccurredAt, Guid? BranchId, string? BranchName, Guid? UserId, string? UserName, string? Reference, string? Status, string LinkTarget, Guid LinkId, string? MergedFrom);

/// <summary>
/// Everything that happened with a patient, newest first (US-07-12, FR-07-032). It is read from where it was recorded and never stored on
/// its own. Medical types are only for readers of medical data, and an answer that may have one is logged first, or refused.
/// </summary>
public sealed class PatientTimeline(Db db, MedicalAccessLog accessLog, IEnumerable<IPatientTimelineSource> sources, IBranchDirectory branches, IUserDirectory users)
{
    private const string Medical = "patients.medical.read";
    private const int DefaultLimit = 20;

    /// <summary>The types of this module, with what they lead to.</summary>
    private static readonly Dictionary<string, string> Own = new(StringComparer.Ordinal)
    {
        ["ProfileCreated"] = "Profile", ["ProfileUpdated"] = "Profile", ["ConsentChanged"] = "Consents", ["AllergyRecorded"] = "Allergies", ["AllergyStatusChanged"] = "Allergies", ["ConditionRecorded"] = "Conditions",
        ["ConditionStatusChanged"] = "Conditions", ["NoteAdded"] = "Notes", ["AllergyAlertAcknowledged"] = "Sale", ["PatientMerged"] = "Profile",
    };

    /// <summary>What somebody sees who may not read medical data (US-07-12-AC2).</summary>
    private static readonly HashSet<string> NotMedical = new(StringComparer.Ordinal) { "ProfileCreated", "ProfileUpdated", "ConsentChanged", TimelineTypes.Sale };

    // Changes of a status are only in the audit log: the records themselves have their present status. It names the patient of that moment.
    // The answer about allergies in general, such as "no known allergies", has the status General. When it only follows from an allergy in the
    // same transaction, it is no event of its own.
    private const string OwnEvents = """
        SELECT * FROM (
            SELECT a.id, CASE WHEN a.after_json ->> 'created' = 'true' THEN 'ProfileCreated' ELSE 'ProfileUpdated' END AS type, a.occurred_at AS at, a.entity_id AS patient_id, a.branch_id, a.actor_user_id AS user_id,
                NULL::text AS user_name, NULL::text AS reference, NULL::text AS status, NULL::uuid AS link_id
            FROM platform.audit_logs a WHERE a.organization_id = @o AND a.entity_type = 'Patient' AND a.entity_id = ANY(@p) AND a.action = 'PATIENTS.PROFILE_CHANGED'
            UNION ALL
            SELECT a.id, 'AllergyStatusChanged', a.occurred_at, (a.after_json ->> 'patientId')::uuid, a.branch_id, a.actor_user_id, NULL, NULL, NULL, NULL
            FROM platform.audit_logs a WHERE a.organization_id = @o AND a.entity_type = 'PatientAllergy' AND a.action = 'PATIENTS.MEDICAL_DATA_CHANGED' AND a.after_json -> 'changedFields' @> '["status"]'
                AND a.entity_id IN (SELECT id FROM patients.patient_allergies WHERE organization_id = @o AND patient_id = ANY(@p))
            UNION ALL
            SELECT a.id, 'ConditionStatusChanged', a.occurred_at, (a.after_json ->> 'patientId')::uuid, a.branch_id, a.actor_user_id, NULL, NULL, NULL, NULL
            FROM platform.audit_logs a WHERE a.organization_id = @o AND a.entity_type = 'PatientCondition' AND a.action = 'PATIENTS.MEDICAL_DATA_CHANGED' AND a.after_json -> 'changedFields' @> '["status"]'
                AND a.entity_id IN (SELECT id FROM patients.patient_conditions WHERE organization_id = @o AND patient_id = ANY(@p))
            UNION ALL
            SELECT a.id, 'AllergyStatusChanged', a.occurred_at, a.entity_id, a.branch_id, a.actor_user_id, NULL, NULL, 'General', NULL
            FROM platform.audit_logs a WHERE a.organization_id = @o AND a.entity_type = 'Patient' AND a.entity_id = ANY(@p) AND a.action = 'PATIENTS.MEDICAL_DATA_CHANGED' AND a.after_json -> 'changedFields' @> '["allergyStatus"]'
                AND NOT EXISTS (SELECT 1 FROM platform.audit_logs b WHERE b.organization_id = @o AND b.correlation_id = a.correlation_id AND b.occurred_at = a.occurred_at AND b.entity_type = 'PatientAllergy')
            UNION ALL
            SELECT id, 'ConsentChanged', recorded_at, COALESCE(merged_from_patient_id, patient_id), branch_id, recorded_by, recorded_by_name, purpose, status, NULL FROM patients.patient_consents WHERE organization_id = @o AND patient_id = ANY(@p)
            UNION ALL
            SELECT id, 'AllergyRecorded', recorded_at, COALESCE(merged_from_patient_id, patient_id), NULL, recorded_by, recorded_by_name, NULL, NULL, NULL FROM patients.patient_allergies WHERE organization_id = @o AND patient_id = ANY(@p)
            UNION ALL
            SELECT id, 'ConditionRecorded', recorded_at, COALESCE(merged_from_patient_id, patient_id), NULL, recorded_by, recorded_by_name, NULL, NULL, NULL FROM patients.patient_conditions WHERE organization_id = @o AND patient_id = ANY(@p)
            UNION ALL
            SELECT id, 'NoteAdded', created_at, COALESCE(merged_from_patient_id, patient_id), branch_id, author_id, author_name, NULL, NULL, NULL FROM patients.patient_notes WHERE organization_id = @o AND patient_id = ANY(@p)
            UNION ALL
            SELECT id, 'AllergyAlertAcknowledged', acknowledged_at, COALESCE(merged_from_patient_id, patient_id), branch_id, acknowledged_by, NULL, NULL, NULL, sale_id FROM patients.allergy_alert_acknowledgements WHERE organization_id = @o AND patient_id = ANY(@p)
            UNION ALL
            SELECT id, 'PatientMerged', merged_at, merged_into_patient_id, NULL, merged_by, NULL, patient_code, NULL, NULL FROM patients.patients WHERE organization_id = @o AND id = ANY(@p) AND merged_at IS NOT NULL) e
        WHERE type = ANY(@types) AND (@at::timestamptz IS NULL OR (at, id) < (@at, @before)) ORDER BY at DESC, id DESC LIMIT @limit
        """;

    public async Task<Result<CursorPage<TimelineItem>>> ListAsync(MedicalAccess access, Guid patientId, TimelineQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(query);
        var (actor, limit, cursor) = (access.Actor, query.Limit ?? DefaultLimit, Cursor.From(query.Cursor));
        var known = Own.Keys.Concat(sources.SelectMany(s => s.Types)).ToHashSet(StringComparer.Ordinal);
        var asked = (query.Types ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        var errors = new List<(string, string)>();
        if (limit is < 1 or > 100) errors.Add(("limit", "COMMON.PAGING_INVALID"));
        if (!asked.IsSubsetOf(known)) errors.Add(("types", "COMMON.VALUE_INVALID"));
        if (!cursor.IsSuccess) errors.Add(("cursor", "COMMON.CURSOR_INVALID"));
        if (errors.Count > 0)
        {
            return Result<CursorPage<TimelineItem>>.Failure(Errors.Validation([.. errors]));
        }

        var types = (asked.Count == 0 ? known : asked).Where(t => NotMedical.Contains(t) || actor.Can(Medical)).ToHashSet(StringComparer.Ordinal);
        foreach (var source in sources.Where(s => !actor.Can(s.Permission)))
        {
            types.ExceptWith(source.Types);
        }

        var branchIds = actor.AllBranches ? null : actor.Branches.Select(b => b.Id).ToArray();
        var after = cursor.Value;
        var read = await db.TransactAsync(async s =>
        {
            var records = await PatientRecord.RecordsOfAsync(s, actor.OrganizationId, patientId, hold: true);
            if (records.Length == 0)
            {
                return Result<(List<TimelineEvent> Events, Guid[] Records, Dictionary<Guid, string> Codes)>.Failure(PatientRecord.NotFound);
            }

            if (!types.IsSubsetOf(NotMedical) && await accessLog.WriteAsync(s, access, records[0], MedicalAccessLog.Timeline) is { } notLogged)
            {
                return Result<(List<TimelineEvent>, Guid[], Dictionary<Guid, string>)>.Failure(notLogged);
            }

            // Every source gives the newest ones it has, and one more than the page tells whether there is a next one.
            var events = await s.QueryAsync(OwnEvents, r => new TimelineEvent(r.Get<Guid>("id"), r.Get<string>("type")!, r.Get<DateTimeOffset>("at"), r.Get<Guid>("patient_id"), r.Get<Guid?>("branch_id"), r.Get<Guid?>("user_id"),
                    r.Get<string>("user_name"), r.Get<string>("reference"), r.Get<string>("status"), r.Get<Guid?>("link_id")),
                ("o", actor.OrganizationId), ("p", records), ("types", types.ToArray()), ("at", after?.At), ("before", after?.Id ?? Guid.Empty), ("limit", limit + 1));
            foreach (var source in sources)
            {
                if (source.Types.Where(types.Contains).ToArray() is { Length: > 0 } wanted)
                {
                    events.AddRange(await source.ReadAsync(s.Transaction!, new TimelineRequest(actor.OrganizationId, records, wanted, branchIds, after?.At, after?.Id ?? Guid.Empty, limit + 1), s.Ct));
                }
            }

            var codes = (await s.QueryAsync("SELECT id, patient_code FROM patients.patients WHERE organization_id = @o AND id = ANY(@p)", r => (Id: r.GetGuid(0), Code: r.GetString(1)), ("o", actor.OrganizationId), ("p", records)))
                .ToDictionary(p => p.Id, p => p.Code);
            return Result<(List<TimelineEvent>, Guid[], Dictionary<Guid, string>)>.Success(([.. events.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Take(limit + 1)], records, codes));
        }, ct);
        if (!read.IsSuccess)
        {
            return Result<CursorPage<TimelineItem>>.Failure(read.Error!);
        }

        // After the transaction, to use one connection at a time.
        var (found, all, codeOf) = read.Value;
        var branchNames = (await branches.ListAsync(actor.OrganizationId, ct)).ToDictionary(b => b.Id, b => b.Name);
        var userNames = found.Exists(e => e.UserName is null) ? (await users.ListAsync(actor.OrganizationId, null, ct)).ToDictionary(u => u.Id, u => u.FullName) : [];
        var items = found.ConvertAll(e => new TimelineItem(e.Id, e.Type, e.OccurredAt, e.BranchId, e.BranchId is { } b ? branchNames.GetValueOrDefault(b) : null, e.UserId, e.UserName ?? (e.UserId is { } u ? userNames.GetValueOrDefault(u) : null),
            e.Reference, e.Status, Own.GetValueOrDefault(e.Type) ?? (e.Type == TimelineTypes.Sale ? "Sale" : "Prescription"), e.LinkId ?? all[0], e.PatientId == all[0] ? null : codeOf.GetValueOrDefault(e.PatientId)));
        return Result<CursorPage<TimelineItem>>.Success(CursorPage<TimelineItem>.From(items, limit, i => new Cursor(i.OccurredAt, i.Id)));
    }
}
