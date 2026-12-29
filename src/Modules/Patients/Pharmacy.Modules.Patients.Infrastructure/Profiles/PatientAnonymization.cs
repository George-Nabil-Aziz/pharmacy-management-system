using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

/// <param name="ConfirmationCode">The code of the patient, typed by the user.</param>
public sealed record AnonymizeInput(string? ConfirmationCode, string? Reason);

public sealed record AnonymizedPatient(Guid Id, string PatientCode, string Status, DateTimeOffset AnonymizedAt);

/// <summary>
/// Removes the identity of a patient for good (US-07-17, FR-07-039): name, contact details, birth, gender, national ID, search
/// keys and all free text about them, also in copies outside this module. What stays: the row with its code, coded medical values,
/// consents, access log, and the documents of other modules with their link to the row. Records that were merged into the patient are
/// the same person, so all of it happens to them too (US-07-15).
/// </summary>
public sealed partial class PatientAnonymization(Db db, TimeProvider clock, IEnumerable<IPatientDocuments> documents, FileExports exports)
{
    /// <summary>Stored instead of the name; migrations of Sales know it too.</summary>
    public const string ReplacementName = "Anonymized patient";

    /// <summary>The kind of the patient data export (US-07-16), and the parameter that names the patient.</summary>
    internal const string ExportKind = "patientData";
    internal const string ExportPatientParameter = "patientId";

    private static readonly Error NotPermitted = new("PATIENTS.ANONYMIZATION_NOT_PERMITTED", "The patient cannot be anonymized now.", ErrorKind.Conflict);

    // Texts that may not be empty by a constraint become '', the others NULL.
    private const string Clear = """
        UPDATE patients.patients SET full_name = @name, name_normalized = NULL, mobile_phone_e164 = NULL, email = NULL, address_line = NULL, date_of_birth = NULL, birth_year = NULL, gender = NULL,
            national_id_encrypted = NULL, national_id_last4 = NULL, deactivation_reason = NULL, merge_reason = NULL, status = CASE WHEN status = 'Merged' THEN status ELSE 'Anonymized' END, anonymized_at = @now, updated_at = @now, updated_by = @u
            WHERE organization_id = @o AND id = ANY(@p);
        UPDATE patients.patient_allergies SET substance_text = CASE WHEN substance_text IS NOT NULL THEN '' END, reaction = NULL, status_reason = NULL WHERE organization_id = @o AND patient_id = ANY(@p);
        UPDATE patients.patient_conditions SET name = '', code = NULL, code_system = NULL, status_reason = NULL WHERE organization_id = @o AND patient_id = ANY(@p);
        UPDATE patients.patient_notes SET text = '' WHERE organization_id = @o AND patient_id = ANY(@p);
        UPDATE patients.patient_consents SET note = NULL WHERE organization_id = @o AND patient_id = ANY(@p) AND note IS NOT NULL;
        UPDATE patients.allergy_alert_acknowledgements SET reason_text = '' WHERE organization_id = @o AND patient_id = ANY(@p) AND reason_text IS NOT NULL;
        """;

    public async Task<Result<AnonymizedPatient>> AnonymizeAsync(Actor actor, Guid patientId, AnonymizeInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        return await db.TransactOnceAsync(request, async s =>
        {
            var patient = await PatientRecord.LockForAnonymizationAsync(s, actor.OrganizationId, patientId);
            if (!patient.IsSuccess)
            {
                return Result<AnonymizedPatient>.Failure(patient.Error!);
            }

            // Complete while the patient is locked, because every merge into them needs the same lock. The patient comes first.
            var records = await PatientRecord.RecordsOfAsync(s, actor.OrganizationId, patientId);
            var identities = await s.QueryAsync("SELECT patient_code, name_normalized, mobile_phone_e164, email FROM patients.patients WHERE organization_id = @o AND id = ANY(@p) ORDER BY id <> @id, id FOR UPDATE",
                r => new Identity(r.GetString(0), r.GetString(1), r.GetString(2), r.Get<string>("email")), ("o", actor.OrganizationId), ("p", records), ("id", patientId));
            var before = identities[0];
            var reason = Text.Clean(input.Reason);
            var errors = new List<(string, string)>();
            if (!string.Equals(Text.Clean(input.ConfirmationCode), before.Code, StringComparison.OrdinalIgnoreCase)) errors.Add(("confirmationCode", "PATIENTS.ANONYMIZE_CONFIRMATION_MISMATCH"));
            if (reason is not { Length: >= 5 and <= 500 }) errors.Add(("reason", "PATIENTS.REASON_REQUIRED"));
            else if (identities.Exists(i => Names(reason, i))) errors.Add(("reason", "PATIENTS.REASON_NAMES_PATIENT")); // the reason stays in the audit log for good
            if (errors.Count > 0)
            {
                return Result<AnonymizedPatient>.Failure(Errors.Validation([.. errors]));
            }

            var blocking = new List<string>();
            foreach (var module in documents)
            {
                blocking.AddRange(await module.FindBlockingReasonsAsync(s.Transaction!, actor.OrganizationId, records, s.Ct));
            }

            if (blocking.Count > 0)
            {
                return Result<AnonymizedPatient>.Failure(NotPermitted with { Extensions = new Dictionary<string, object?> { ["blockingReasons"] = blocking } });
            }

            var now = clock.GetUtcNow();
            await s.ExecuteAsync(Clear, ("name", ReplacementName), ("now", now), ("u", actor.UserId), ("o", actor.OrganizationId), ("p", records));
            foreach (var module in documents)
            {
                await module.AnonymizeAsync(s.Transaction!, actor.OrganizationId, records, ReplacementName, s.Ct);
            }

            foreach (var id in records)
            {
                await Idempotency.EditResponsesAsync(s, actor.OrganizationId, id, response => ReplaceName(response, id));
            }

            await s.AuditAsync(actor, "PATIENTS.ANONYMIZED", "Patient", patientId, new { status = patient.Value!.Status }, new { status = "Anonymized", reason, mergedRecords = records.Length - 1 });
            foreach (var id in records)
            {
                await exports.DeleteFilesAsync(s, actor.OrganizationId, ExportKind, ExportPatientParameter, id.ToString()); // last: a file does not come back when the transaction fails
            }

            return Result<AnonymizedPatient>.Success(new AnonymizedPatient(patientId, before.Code, "Anonymized", now));
        }, ct);
    }

    private sealed record Identity(string Code, string Name, string Phone, string? Email);

    /// <summary>
    /// Two words of the name are enough, because people rarely write all of it. One word alone may be an ordinary word. Any 14 digits
    /// can be a national ID, whether it is recorded or not.
    /// </summary>
    private static bool Names(string reason, Identity patient)
    {
        var name = patient.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var number = SearchText.CompactNumber(reason);
        return name.Intersect(SearchText.Normalize(reason).Split(' ')).Count() >= Math.Min(2, name.Count)
            || number.Contains(patient.Phone[^9..], StringComparison.Ordinal)
            || FourteenDigits().IsMatch(number)
            || (patient.Email is { } email && reason.Contains(email, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex("[0-9]{14}")]
    private static partial Regex FourteenDigits();

    /// <summary>Stored answers of the last day that would be sent again: <c>{ id, fullName }</c> of a sale, <c>patientId</c> with <c>patientName</c> of a prescription.</summary>
    private static void ReplaceName(JsonNode? node, Guid patientId)
    {
        if (node is JsonArray list)
        {
            foreach (var item in list)
            {
                ReplaceName(item, patientId);
            }
        }
        else if (node is JsonObject fields)
        {
            Replace(fields, "id", "fullName", patientId);
            Replace(fields, "patientId", "patientName", patientId);
            foreach (var field in fields)
            {
                ReplaceName(field.Value, patientId);
            }
        }

        static void Replace(JsonObject fields, string id, string name, Guid patientId)
        {
            if (fields[id] is JsonValue value && value.TryGetValue<Guid>(out var found) && found == patientId && fields[name] is not null)
            {
                fields[name] = ReplacementName;
            }
        }
    }
}
