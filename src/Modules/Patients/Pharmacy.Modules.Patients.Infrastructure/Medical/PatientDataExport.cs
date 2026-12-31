using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Patients.Infrastructure.Profiles;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <summary>
/// A complete copy of what is stored about one patient, as JSON, for a patient who asks for it (US-07-16, FR-07-038). It has no names of
/// users, no images and nothing about other patients. The access log has one entry for each finished file, in the transaction that
/// finishes it: without the entry there is no file.
/// </summary>
public sealed class PatientDataExport(
    Db db, TimeProvider clock, MedicalAccessLog accessLog, ISettingsReader settings, IActiveIngredientQueries ingredients, NationalIdProtector protector, IEnumerable<IPatientExportSection> sections) : IFileExportKind
{
    /// <summary>Changes when a property gets another meaning or goes away.</summary>
    private const int SchemaVersion = 1;
    private const string Permission = "patients.data.export";
    internal const string Audit = "PATIENTS.DATA_EXPORTED";
    private const string Hidden = "hidden-by-setting";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) }; // Arabic stays readable

    internal sealed record Request(Guid PatientId, Guid? BranchId, string Endpoint);

    public string Kind => PatientAnonymization.ExportKind;

    public TimeSpan Lifetime => TimeSpan.FromDays(7);

    public Error? Check(Actor actor, FileExport export) => ExportAccess.Require(actor, null, Permission);

    public async Task<Result<ExportedFile>> WriteAsync(Actor actor, FileExport export, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(export);
        var organizationId = export.OrganizationId;
        var collect = await settings.GetAsync(PharmacySettings.CollectNationalId, organizationId, null, cancellationToken);
        await using var s = await db.OpenAsync(cancellationToken);
        var records = await PatientRecord.RecordsOfAsync(s, organizationId, export.Read<Request>().PatientId); // the whole person, also when the patient was merged after the request
        var patientId = records[0];
        var people = await s.QueryAsync("""
            SELECT id, patient_code, full_name, mobile_phone_e164, email, address_line, date_of_birth, birth_year, gender, status, allergy_status, national_id_encrypted, created_at, anonymized_at, merged_at
            FROM patients.patients WHERE organization_id = @o AND id = ANY(@p) ORDER BY id <> @id, id
            """, r => new
            {
                PatientCode = r.Get<string>("patient_code")!, FullName = r.Get<string>("full_name"), MobilePhone = r.Get<string>("mobile_phone_e164"), Email = r.Get<string>("email"), AddressLine = r.Get<string>("address_line"),
                DateOfBirth = r.Get<DateOnly?>("date_of_birth"), BirthYear = r.Get<short?>("birth_year"), Gender = r.Get<string>("gender"), Status = r.Get<string>("status")!, AllergyStatus = r.Get<string>("allergy_status"),
                NationalId = r.Get<byte[]>("national_id_encrypted") is not { } encrypted ? null : collect ? protector.Reveal(organizationId, r.Get<Guid>("id"), encrypted) ?? "" : Hidden,
                RegisteredAt = r.Get<DateTimeOffset>("created_at"), AnonymizedAt = r.Get<DateTimeOffset?>("anonymized_at"), MergedAt = r.Get<DateTimeOffset?>("merged_at"),
            }, ("o", organizationId), ("p", records), ("id", patientId));
        var patient = people[0];
        if (people.Exists(p => p.NationalId is ""))
        {
            return Result<ExportedFile>.Failure(PatientService.NationalIdUnavailable);
        }

        var allergies = await AllergyService.ReadAsync(s, organizationId, patientId, includeInactive: true);
        var names = await ingredients.FindAsync(organizationId, [.. allergies.Items.Select(a => a.ActiveIngredientId).OfType<Guid>().Distinct()], cancellationToken);
        long count = 0;
        await using var writer = new Utf8JsonWriter(output, new JsonWriterOptions { Indented = true, Encoder = Json.Encoder });
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", SchemaVersion);
        writer.WriteString("generatedAt", clock.GetUtcNow());
        writer.WritePropertyName("demographics");
        JsonSerializer.Serialize(writer, new { patient.PatientCode, patient.FullName, patient.MobilePhone, patient.Email, patient.AddressLine, patient.DateOfBirth, patient.BirthYear, patient.Gender, patient.Status, patient.AllergyStatus, patient.NationalId, patient.RegisteredAt, patient.AnonymizedAt }, Json);
        if (people.Count > 1)
        {
            await WriteAsync("mergedRecords", Rows(people.Skip(1).Select(p => new { p.PatientCode, p.FullName, p.MobilePhone, p.Email, p.AddressLine, p.DateOfBirth, p.BirthYear, p.Gender, p.NationalId, p.RegisteredAt, p.MergedAt })));
        }

        await WriteAsync("consents", s.StreamAsync("SELECT purpose, status, method, note, recorded_at FROM patients.patient_consents WHERE organization_id = @o AND patient_id = @p ORDER BY seq",
            r => (object)new { Purpose = r.GetString(0), Status = r.GetString(1), Method = r.GetString(2), Note = r.Get<string>("note"), RecordedAt = r.GetFieldValue<DateTimeOffset>(4) }, ("o", organizationId), ("p", patientId)));
        await WriteAsync("allergies", Rows(allergies.Items.Select(a =>
        {
            var name = a.ActiveIngredientId is { } id ? names.GetValueOrDefault(id) : null;
            return new { a.SubstanceType, IngredientNameEn = name?.NameEn, IngredientNameAr = name?.NameAr, a.SubstanceText, a.Reaction, a.Severity, a.Source, a.Status, a.StatusReason, a.RecordedAt };
        })));
        await WriteAsync("conditions", Rows((await ConditionService.ReadAsync(s, organizationId, patientId)).Items.Select(c => new { c.Name, c.Code, c.CodeSystem, c.OnsetYear, c.Status, c.StatusReason, c.RecordedAt })));
        await WriteAsync("notes", Rows((await NoteService.ReadAsync(s, organizationId, patientId)).Items.Select(n => new { n.Id, n.Text, n.AmendsNoteId, n.CreatedAt })));
        foreach (var section in sections.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            await WriteAsync(section.Name, section.ReadAsync(organizationId, records, cancellationToken));
        }

        await WriteAsync("allergyAcknowledgements", s.StreamAsync("""
            SELECT medicine_id, active_ingredient_id, reason_code, reason_text, acknowledged_at FROM patients.allergy_alert_acknowledgements WHERE organization_id = @o AND patient_id = @p ORDER BY acknowledged_at, id
            """, r => (object)new { MedicineId = r.GetGuid(0), ActiveIngredientId = r.GetGuid(1), ReasonCode = r.GetString(2), ReasonText = r.Get<string>("reason_text"), AcknowledgedAt = r.GetFieldValue<DateTimeOffset>(4) }, ("o", organizationId), ("p", patientId)));
        writer.WriteEndObject();
        await writer.FlushAsync(cancellationToken);
        if (!(await PatientRecord.RecordsOfAsync(s, organizationId, patientId)).SequenceEqual(records))
        {
            throw new InvalidOperationException("A patient was merged while the file was written."); // parts of it may be missing: the job writes it again
        }

        return Result<ExportedFile>.Success(new ExportedFile(FileName(patient.PatientCode, patient.AnonymizedAt is not null), "application/json; charset=utf-8", count));

        async Task WriteAsync(string name, IAsyncEnumerable<object> rows)
        {
            writer.WriteStartArray(name);
            await foreach (var row in rows)
            {
                JsonSerializer.Serialize(writer, row, row.GetType(), Json);
                count++;
                if (writer.BytesPending > 64 * 1024)
                {
                    await writer.FlushAsync(cancellationToken);
                }
            }

            writer.WriteEndArray();
        }
    }

    public async Task OnFinishedAsync(DbSession s, Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(export);
        var request = export.Read<Request>();
        if (export.Status == ExportStatus.Completed)
        {
            // The patient may have been anonymized while the file was written. The lock makes one of both wait for the other: either the
            // anonymization finds the finished file and deletes it, or this throws and the file is written again without the person. The same
            // for a merge of the patient into another one: the name of the file has the code of the patient who remains.
            var person = (await PatientRecord.ResolveAsync(s, export.OrganizationId, request.PatientId))!.Value;
            var patient = (await s.FirstAsync("SELECT patient_code, anonymized_at IS NOT NULL FROM patients.patients WHERE organization_id = @o AND id = @p FOR SHARE",
                r => FileName(r.GetString(0), r.GetBoolean(1)), ("o", export.OrganizationId), ("p", person)))!;
            if (patient != export.FileName)
            {
                throw new InvalidOperationException("The patient was anonymized or merged while the file was written.");
            }

            var access = new MedicalAccess(actor, request.BranchId, request.Endpoint) { AccessType = "Export" };
            if (await accessLog.WriteAsync(s, access, person, MedicalAccessLog.FullExport) is { } notLogged)
            {
                throw new InvalidOperationException(notLogged.Message);
            }
        }

        await s.AuditAsync(actor, Audit, "Patient", request.PatientId, after: new { exportId = export.Id, outcome = export.Status, export.RowCount, export.FailureCode }, branchId: request.BranchId);
    }

    public Task OnDownloadAsync(DbSession s, Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        return s.AuditAsync(actor, Audit, "Patient", export.Read<Request>().PatientId, after: new { exportId = export.Id, outcome = "Downloaded" });
    }

    /// <summary>Also tells whether the person was still in the data when the file was written.</summary>
    private static string FileName(string patientCode, bool anonymized) => $"{patientCode}{(anonymized ? "-anonymized" : "")}.json";

    private static async IAsyncEnumerable<object> Rows(IEnumerable<object> rows)
    {
        await Task.CompletedTask;
        foreach (var row in rows)
        {
            yield return row;
        }
    }
}

/// <summary>Asks for the file. Not in <see cref="PatientDataExport"/>, because <see cref="FileExports"/> itself needs every kind.</summary>
public sealed class PatientDataRequests(Db db, FileExports exports)
{
    public async Task<Result<FileExportView>> RequestAsync(MedicalAccess access, Guid patientId, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        return await db.TransactOnceAsync(request, async s =>
        {
            if (await PatientRecord.ResolveAsync(s, access.Actor.OrganizationId, patientId) is not { } person)
            {
                return Result<FileExportView>.Failure(PatientRecord.NotFound);
            }

            var requested = await exports.RequestAsync(s, access.Actor, PatientAnonymization.ExportKind, null, new PatientDataExport.Request(person, access.BranchId, access.Endpoint));
            if (requested.IsSuccess)
            {
                await s.AuditAsync(access.Actor, PatientDataExport.Audit, "Patient", person, after: new { exportId = requested.Value!.Id, outcome = "Requested" }, branchId: access.BranchId);
            }

            return requested;
        }, ct);
    }
}
