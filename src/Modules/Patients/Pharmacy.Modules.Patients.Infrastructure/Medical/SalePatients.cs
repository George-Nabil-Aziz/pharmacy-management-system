using System.Data.Common;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

/// <summary>The patient of a sale and the allergy alerts for its medicines (US-07-06, US-07-07).</summary>
public sealed class SalePatients(Db db, MedicalAccessLog accessLog, ICatalogQueries catalog, ISettingsReader settings) : ISalePatients
{
    private const int MaxMedicines = 100;
    private const string Block = "Block";
    private static readonly Error AcknowledgementRequired = new("PATIENTS.ALLERGY_ACKNOWLEDGEMENT_REQUIRED", "The patient is allergic to an ingredient of a medicine. This must be acknowledged first.", ErrorKind.Unprocessable);
    private static readonly Error Blocked = new("PATIENTS.ALLERGY_BLOCKED", "The patient is allergic to an ingredient of a medicine. It cannot be sold to this patient.", ErrorKind.Unprocessable);

    private static readonly Error NotCheckable = Errors.Validation(("medicineIds", "PATIENTS.INVALID_ALLERGY_CHECK"));

    private sealed record Allergy(Guid Id, Guid? IngredientId, string Severity, string? Reaction, DateTimeOffset ChangedAt);

    private sealed record Found(IReadOnlyList<AllergyMatch> Matches, int FreeTexts);

    public async Task<AllergyCheckResult> CheckAsync(SaleAccess access, Guid patientId, IReadOnlyCollection<Guid> medicineIds, bool withDetail, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(medicineIds);
        var ids = medicineIds.Distinct().ToList();
        var mode = await settings.GetAsync(PharmacySettings.AllergyAlertMode, access.OrganizationId, null, cancellationToken);
        var result = await db.TransactAsync(async s =>
        {
            var medicines = ids.Count is >= 1 and <= MaxMedicines ? await catalog.GetMedicinesAsync(access.OrganizationId, null, ids, s.Transaction, s.Ct) : null;
            if (medicines is null || medicines.Count < ids.Count)
            {
                return Result<AllergyCheck>.Failure(NotCheckable);
            }

            // Somebody merged is checked with the allergies of the whole person, and the answer names the patient who remains.
            var person = await PatientRecord.ResolveAsync(s, access.OrganizationId, patientId) ?? patientId;
            var patient = await LockAndLogAsync(s, access, person);
            if (!patient.IsSuccess)
            {
                return Result<AllergyCheck>.Failure(patient.Error!);
            }

            var found = await FindAsync(s, access.OrganizationId, person, medicines, withDetail);
            return Result<AllergyCheck>.Success(new AllergyCheck(
                person, mode, found.Matches, found.FreeTexts, patient.Value!.AllergyStatus, [.. medicines.Values.Where(m => m.ActiveIngredients.Count == 0).Select(m => m.Id)]));
        }, cancellationToken);
        return new AllergyCheckResult(result.Value, ToFailure(result.Error));
    }

    public async Task<SalePatientResult> CheckForSaleAsync(
        DbTransaction transaction, SaleAccess access, Guid patientId, IReadOnlyCollection<Guid> medicineIds, IReadOnlyList<AllergyAcknowledgement?> acknowledgements, string mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(medicineIds);
        ArgumentNullException.ThrowIfNull(acknowledgements);
        if (InvalidReasons(acknowledgements) is { } invalid)
        {
            return Refused(invalid);
        }

        var s = DbSession.Join(transaction, cancellationToken);
        var patient = await LockAndLogAsync(s, access, patientId);
        if (!patient.IsSuccess)
        {
            return Refused(patient.Error!);
        }

        // Severity and reaction are never part of an error (SPEC-07 §12); the POS asks for the check again to show them.
        var ids = medicineIds.Distinct().ToList();
        var medicines = await catalog.GetMedicinesAsync(access.OrganizationId, null, ids, transaction, cancellationToken);
        if (medicines.Count < ids.Count)
        {
            return Refused(NotCheckable); // nothing may be sold that was not compared with the allergies
        }

        var matches = (await FindAsync(s, access.OrganizationId, patientId, medicines, withDetail: false)).Matches;
        var given = acknowledgements.OfType<AllergyAcknowledgement>().ToLookup(a => (a.MedicineId, a.AllergyId));
        AllergyAcknowledgement? Given(AllergyMatch m) // the one from the prescription first, unless the allergy was changed since
            => given[(m.MedicineId, m.AllergyId)].Where(a => a.AllergyChangedAt is null || a.AllergyChangedAt == m.ChangedAt).OrderBy(a => a.AllergyChangedAt is null).FirstOrDefault();
        var open = mode == Block ? matches : [.. matches.Where(m => Given(m) is null)];
        if (open.Count > 0)
        {
            return Refused((mode == Block ? Blocked : AcknowledgementRequired) with { Extensions = new Dictionary<string, object?> { ["patientId"] = patientId, ["matches"] = open } });
        }

        return new SalePatientResult(new SalePatient(patientId, patient.Value!.FullName, [.. matches.Select(m =>
        {
            var reason = Given(m)!;
            return new AcknowledgedMatch(m.MedicineId, m.AllergyId, m.ActiveIngredientId, reason.ReasonCode!, Text.Clean(reason.ReasonText), reason.AllergyChangedAt);
        })]), null);
    }

    public async Task<PatientFailure?> TryLogRefusalAsync(SaleAccess access, Guid patientId, CancellationToken cancellationToken)
        => ToFailure((await db.TransactAsync(async s => await LogAsync(s, access, patientId) is { } error ? Result.Failure(error) : Result.Success(), cancellationToken)).Error);

    public async Task AcknowledgeAsync(
        DbTransaction transaction, SaleAccess access, Guid saleId, Guid patientId, Guid acknowledgedBy, DateTimeOffset at, IReadOnlyList<AcknowledgedLine> lines, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(lines);
        await DbSession.Join(transaction, cancellationToken).ExecuteAsync("""
            INSERT INTO patients.allergy_alert_acknowledgements (id, organization_id, branch_id, patient_id, patient_allergy_id, active_ingredient_id, medicine_id, sale_id, sale_line_id, prescription_item_id,
                reason_code, reason_text, acknowledged_by, acknowledged_at)
            SELECT n.id, @o, @b, @p, n.allergy, n.ingredient, n.medicine, @sale, n.line, n.item, n.code, n.text, @by, @at
            FROM unnest(@ids, @allergies, @ingredients, @medicines, @lines, @items, @codes, @texts) AS n (id, allergy, ingredient, medicine, line, item, code, text)
            """, ("o", access.OrganizationId), ("b", access.BranchId), ("p", patientId), ("sale", saleId), ("by", acknowledgedBy), ("at", at.ToUniversalTime()),
            ("ids", lines.Select(_ => Guid.CreateVersion7()).ToArray()), ("allergies", lines.Select(l => l.Match.AllergyId).ToArray()), ("ingredients", lines.Select(l => l.Match.ActiveIngredientId).ToArray()),
            ("medicines", lines.Select(l => l.Match.MedicineId).ToArray()), ("lines", lines.Select(l => l.SaleLineId).ToArray()), ("items", lines.Select(l => l.PrescriptionItemId).ToArray()),
            ("codes", lines.Select(l => l.Match.ReasonCode).ToArray()), ("texts", lines.Select(l => l.Match.ReasonText).ToArray()));
    }

    private async Task<Result<PatientRecord>> LockAndLogAsync(DbSession s, SaleAccess access, Guid patientId)
    {
        var patient = await PatientRecord.LockForUseAsync(s, access.OrganizationId, patientId);
        return patient.IsSuccess && await LogAsync(s, access, patientId) is { } error ? Result<PatientRecord>.Failure(error) : patient;
    }

    private Task<Error?> LogAsync(DbSession s, SaleAccess access, Guid patientId)
        => accessLog.WriteAsync(s, new MedicalAccess(MedicalAccessLog.ActorOf(access.OrganizationId, access.UserId, access.UserName, access.TraceId), access.BranchId, access.Endpoint) { AccessType = "AllergyCheck" },
            patientId, MedicalAccessLog.AllergyStatus, MedicalAccessLog.Allergies);

    private static async Task<Found> FindAsync(DbSession s, Guid organizationId, Guid patientId, IReadOnlyDictionary<Guid, CatalogMedicine> medicines, bool withDetail)
    {
        var allergies = (await s.QueryAsync("SELECT id, active_ingredient_id, severity, reaction, updated_at FROM patients.patient_allergies WHERE organization_id = @o AND patient_id = @p AND status = 'Active' ORDER BY recorded_at, id",
            r => new Allergy(r.GetGuid(0), r.Get<Guid?>("active_ingredient_id"), r.GetString(2), r.Get<string>("reaction"), r.GetFieldValue<DateTimeOffset>(4)), ("o", organizationId), ("p", patientId))).ToDictionary(a => a.Id);
        var pairs = AllergyRules.Match(medicines.Values.Select(m => (m.Id, (IReadOnlyCollection<Guid>)[.. m.ActiveIngredients.Select(i => i.Id)])), [.. allergies.Values.Select(a => (a.Id, a.IngredientId))]);
        return new Found([.. pairs.Select(p =>
        {
            var allergy = allergies[p.AllergyId];
            var ingredient = medicines[p.MedicineId].ActiveIngredients.First(i => i.Id == allergy.IngredientId);
            return new AllergyMatch(p.MedicineId, p.AllergyId, ingredient.Id, ingredient.NameEn, ingredient.NameAr, withDetail ? allergy.Severity : null, withDetail ? allergy.Reaction : null, !withDetail, allergy.ChangedAt);
        })], allergies.Values.Count(a => a.IngredientId is null));
    }

    private static Error? InvalidReasons(IReadOnlyList<AllergyAcknowledgement?> acknowledgements)
    {
        var errors = new List<(string, string)>();
        for (var i = 0; i < acknowledgements.Count; i++)
        {
            var given = acknowledgements[i];
            if (!AllergyRules.IsReason(given?.ReasonCode)) errors.Add(($"allergyAcknowledgements[{i}].reasonCode", "PATIENTS.ALLERGY_ACK_REASON_REQUIRED"));
            else if (!AllergyRules.IsReasonText(given!.ReasonCode, Text.Clean(given.ReasonText))) errors.Add(($"allergyAcknowledgements[{i}].reasonText", "PATIENTS.ALLERGY_ACK_REASON_REQUIRED"));
        }

        return errors.Count > 0 ? Errors.Validation([.. errors]) : null;
    }

    private static SalePatientResult Refused(Error error) => new(null, ToFailure(error));

    private static PatientFailure? ToFailure(Error? error) => error is null ? null : new(error.Code, error.Message, error.Kind.ToString(), error.FieldErrors, error.Extensions);
}
