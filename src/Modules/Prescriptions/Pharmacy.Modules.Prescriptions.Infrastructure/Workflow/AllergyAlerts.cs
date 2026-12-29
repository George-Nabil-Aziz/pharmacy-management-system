using System.Data.Common;
using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

public sealed record AlertOverrideInput(string? AlertType, string? AlertKey, Guid? ItemId, string? Reason);

/// <summary>
/// Allergy alerts of a prescription and their acknowledgement (US-08-17). The comparison is the one of the Patients module; this
/// module has no allergy data. The check runs in its own transaction, which writes the access log, so call it before opening one.
/// </summary>
public sealed partial class AllergyAlerts(Db db, ISalePatients patients, TimeProvider clock, ILogger<AllergyAlerts> logger) : IAcknowledgedAlerts
{
    private const string Allergy = "Allergy";
    private const string MedicalDetail = "patients.medical.read";
    private static readonly string[] PatientStates = ["PATIENTS.PATIENT_INACTIVE", "PATIENTS.PATIENT_MERGED", "PATIENTS.PATIENT_ANONYMIZED"];

    private sealed record Item(Guid Id, Guid MedicineId);

    public Task<Result<PrescriptionAlerts>> GetAsync(BranchAccess access, Guid prescriptionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        return ReadAsync(Of(access), prescriptionId, access.Actor.Can(MedicalDetail), ct);
    }

    /// <summary>Compares the medicines of the items and their approved substitutes. Fails when there is no such prescription or the access could not be logged. A check that is not possible is a result, because it does not block.</summary>
    internal async Task<Result<PrescriptionAlerts>> ReadAsync(SaleAccess access, Guid prescriptionId, bool withDetail, CancellationToken ct)
    {
        List<(Guid? Patient, Guid? Item, Guid? Medicine)> rows;
        IReadOnlyList<AcknowledgedAlert> acknowledged;
        await using (var s = await db.OpenAsync(ct))
        {
            rows = await s.QueryAsync("""
                SELECT p.patient_id, i.id, i.medicine_id FROM prescriptions.prescriptions p
                LEFT JOIN LATERAL (
                    SELECT id, medicine_id, line_no, 0 AS position FROM prescriptions.prescription_items WHERE organization_id = @o AND prescription_id = p.id AND NOT is_removed AND medicine_id IS NOT NULL
                    UNION ALL SELECT n.id, u.substitute_medicine_id, n.line_no, 1 FROM prescriptions.prescription_item_substitutions u JOIN prescriptions.prescription_items n ON n.organization_id = u.organization_id AND n.id = u.prescription_item_id
                        WHERE u.organization_id = @o AND u.prescription_id = p.id AND u.is_active) i ON true
                WHERE p.organization_id = @o AND p.branch_id = @b AND p.id = @id ORDER BY i.line_no, i.position
                """, r => (r.Get<Guid?>("patient_id"), r.Get<Guid?>("id"), r.Get<Guid?>("medicine_id")), ("o", access.OrganizationId), ("b", access.BranchId), ("id", prescriptionId));
            acknowledged = await FindAsync(s, access.OrganizationId, access.BranchId, [.. rows.Select(r => r.Item).OfType<Guid>()]);
        }

        if (rows.Count == 0)
        {
            return Result<PrescriptionAlerts>.Failure(PrescriptionErrors.NotFound);
        }

        Item[] items = [.. rows.Where(r => r.Item is not null).Select(r => new Item(r.Item!.Value, r.Medicine!.Value))];
        if (rows[0].Patient is not { } patientId)
        {
            return Without(PrescriptionAlerts.NoPatient);
        }

        if (items.Length == 0)
        {
            return Without(PrescriptionAlerts.Checked);
        }

        AllergyCheckResult result;
        try
        {
            result = await patients.CheckAsync(access, patientId, [.. items.Select(i => i.MedicineId).Distinct()], withDetail, ct);
        }
        catch (Exception ex) when (ex is DbException or TimeoutException)
        {
            LogUnavailable(ex, prescriptionId);
            return Without(PrescriptionAlerts.Unavailable);
        }

        if (result.Check is not { } check)
        {
            var failure = result.Failure!;
            return PatientStates.Contains(failure.Code) ? Without(PrescriptionAlerts.Unavailable)
                : Result<PrescriptionAlerts>.Failure(new Error(failure.Code, failure.Message, Enum.Parse<ErrorKind>(failure.Kind), failure.FieldErrors));
        }

        return Result<PrescriptionAlerts>.Success(new PrescriptionAlerts(PrescriptionAlerts.Checked, check.Mode, [.. items.SelectMany(i => check.Matches.Where(m => m.MedicineId == i.MedicineId).Select(m =>
        {
            var given = acknowledged.FirstOrDefault(a => a.PrescriptionItemId == i.Id && a.MedicineId == m.MedicineId && a.AllergyId == m.AllergyId && a.AllergyChangedAt == m.ChangedAt);
            return new PrescriptionAlert(Allergy, i.Id, m.MedicineId, AlertKey.Of(m.MedicineId, m.AllergyId, m.ChangedAt), m.IngredientNameEn, m.IngredientNameAr, "ActiveIngredient", m.Severity, m.Reaction, m.DetailRestricted,
                given is null ? null : new AlertAcknowledgement(withDetail ? given.Reason : null, given.AcknowledgedByName, given.AcknowledgedAt));
        }))], check.UnmatchedFreeTextAllergyCount, check.MedicinesWithoutIngredients));

        static Result<PrescriptionAlerts> Without(string status) => Result<PrescriptionAlerts>.Success(new PrescriptionAlerts(status, null, [], 0, []));
    }

    /// <summary>Stores who takes the medicine as right in spite of the allergy, and why. The answer has all alerts, so they need not be read (and logged) again.</summary>
    public async Task<Result<PrescriptionAlerts>> AcknowledgeAsync(BranchAccess access, Guid prescriptionId, AlertOverrideInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(input);
        var errors = new FieldErrors();
        errors.AddIf(input.AlertType != Allergy, "alertType", "COMMON.VALUE_INVALID");
        errors.AddIf(input.ItemId is null, "itemId", "COMMON.REQUIRED");
        errors.AddIf(input.AlertKey is null, "alertKey", "COMMON.REQUIRED");
        if (errors.ToError() is { } invalid)
        {
            return Result<PrescriptionAlerts>.Failure(invalid);
        }

        if (Text.Clean(input.Reason) is not { Length: >= 10 and <= 500 } reason)
        {
            return Result<PrescriptionAlerts>.Failure(PrescriptionErrors.OverrideReasonRequired);
        }

        var read = await GetAsync(access, prescriptionId, ct);
        if (read.Value is not { } alerts)
        {
            return read;
        }

        if (alerts.Alerts.FirstOrDefault(a => a.ItemId == input.ItemId && a.AlertKey == input.AlertKey) is not { } alert)
        {
            return Result<PrescriptionAlerts>.Failure(PrescriptionErrors.NotFound); // no such alert, or no longer
        }

        if (alert.Acknowledgement is not null)
        {
            return read;
        }

        var now = clock.GetUtcNow();
        return await db.TransactAsync(async s =>
        {
            var prescription = await PrescriptionRecord.LockAsync(s, access, prescriptionId, ifMatch: null);
            if (prescription.Value is not { } p || !PrescriptionStatus.IsOpen(p.Status) || p.PatientId is not { } patientId)
            {
                return Result<PrescriptionAlerts>.Failure(prescription.Error ?? PrescriptionErrors.InvalidStatus);
            }

            var (_, allergyId, changedAt) = AlertKey.Parse(alert.AlertKey);
            var id = Guid.CreateVersion7();
            var added = await s.ExecuteAsync("""
                INSERT INTO prescriptions.prescription_alert_overrides (id, organization_id, branch_id, prescription_id, prescription_item_id, alert_type, alert_key, patient_id, medicine_id, patient_allergy_id, allergy_changed_at, reason,
                    overridden_by, overridden_by_name, overridden_at)
                VALUES (@id, @o, @b, @p, @item, 'Allergy', @key, @patient, @medicine, @allergy, @changed, @reason, @u, @name, @now)
                ON CONFLICT (organization_id, prescription_item_id, alert_type, alert_key) DO NOTHING
                """, ("id", id), ("o", access.Actor.OrganizationId), ("b", access.BranchId), ("p", prescriptionId), ("item", alert.ItemId), ("key", alert.AlertKey), ("patient", patientId), ("medicine", alert.MedicineId),
                ("allergy", allergyId), ("changed", changedAt), ("reason", reason), ("u", access.Actor.UserId), ("name", access.Actor.FullName), ("now", now));
            if (added > 0)
            {
                await s.AuditAsync(access.Actor, "PRESCRIPTIONS.ALERT_OVERRIDDEN", "Prescription", prescriptionId, after: new { itemId = alert.ItemId, alertType = Allergy, alert.AlertKey }, branchId: access.BranchId);
            }

            // Somebody else can have been faster; then the first acknowledgement counts.
            var stored = (await FindAsync(s, access.Actor.OrganizationId, access.BranchId, [alert.ItemId])).First(a => a.MedicineId == alert.MedicineId && a.AllergyId == allergyId && a.AllergyChangedAt == changedAt);
            return Result<PrescriptionAlerts>.Success(alerts with
            {
                Alerts = [.. alerts.Alerts.Select(a => a == alert ? a with { Acknowledgement = new AlertAcknowledgement(access.Actor.Can(MedicalDetail) ? stored.Reason : null, stored.AcknowledgedByName, stored.AcknowledgedAt) } : a)],
            });
        }, ct);
    }

    public async Task<IReadOnlyList<AcknowledgedAlert>> FindAsync(Guid organizationId, Guid branchId, IReadOnlyCollection<Guid> itemIds, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        if (transaction is not null)
        {
            return await FindAsync(DbSession.Join(transaction, cancellationToken), organizationId, branchId, itemIds);
        }

        await using var s = await db.OpenAsync(cancellationToken);
        return await FindAsync(s, organizationId, branchId, itemIds);
    }

    private static async Task<IReadOnlyList<AcknowledgedAlert>> FindAsync(DbSession s, Guid organizationId, Guid branchId, IReadOnlyCollection<Guid> itemIds)
        => itemIds.Count == 0 ? [] : await s.QueryAsync("""
            SELECT prescription_item_id, medicine_id, patient_allergy_id, allergy_changed_at, reason, overridden_by, overridden_by_name, overridden_at FROM prescriptions.prescription_alert_overrides
            WHERE organization_id = @o AND branch_id = @b AND prescription_item_id = ANY(@items) AND alert_type = 'Allergy' ORDER BY overridden_at, id
            """, r => new AcknowledgedAlert(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetFieldValue<DateTimeOffset>(3), r.GetString(4), r.GetGuid(5), r.GetString(6), r.GetFieldValue<DateTimeOffset>(7)),
            ("o", organizationId), ("b", branchId), ("items", itemIds.ToArray()));

    internal static SaleAccess Of(BranchAccess access)
        => new(access.Actor.OrganizationId, access.BranchId, access.Actor.UserId, access.Actor.FullName, access.Endpoint, access.Actor.CorrelationId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The allergies could not be checked for prescription {PrescriptionId}")]
    private partial void LogUnavailable(Exception exception, Guid prescriptionId);
}
