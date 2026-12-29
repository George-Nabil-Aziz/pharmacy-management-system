using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <param name="Acknowledgements">What was chosen so far. With one for every match the answer tells which approval the sale needs.</param>
/// <param name="PrescriptionItemIds">The items that the cart dispenses.</param>
public sealed record AllergyCheckInput(IReadOnlyList<Guid>? MedicineIds, IReadOnlyList<AllergyAcknowledgement?>? Acknowledgements, IReadOnlyList<Guid>? PrescriptionItemIds = null);

/// <summary>A match that somebody acknowledged on the prescription in the cart. It is not asked again (US-08-17).</summary>
public sealed record PrescribedAcknowledgement(Guid MedicineId, Guid AllergyId, string By, DateTimeOffset At);

/// <param name="CanAcknowledge">False: somebody with the permission must approve with their own credentials (BR-07-011).</param>
/// <param name="RequiredOverride">What to send to <c>POST /branches/{branchId}/auth/override</c>; null while a match has no acknowledgement or when none is needed.</param>
public sealed record AllergyCheckView(
    Guid PatientId, string Mode, IReadOnlyList<AllergyMatch> Matches, int UnmatchedFreeTextAllergyCount, string AllergyStatus, IReadOnlyList<Guid> MedicinesWithoutIngredients, string Disclaimer,
    bool CanAcknowledge, SaleOverrideRequest? RequiredOverride, IReadOnlyList<PrescribedAcknowledgement> AcknowledgedOnPrescription);

/// <summary>The patient of a sale with somebody who answers for the allergy alerts.</summary>
/// <param name="AcknowledgedBy">Who answers for the matches that were acknowledged at the POS; null when there are none.</param>
/// <param name="OnPrescription">The matches that were acknowledged on the prescription, with who did it there.</param>
internal sealed record LinkedPatient(SalePatient Patient, Guid? AcknowledgedBy, IReadOnlyList<AcknowledgedAlert> OnPrescription);

/// <summary>Links a patient to a sale and makes sure that somebody who may do so acknowledged the allergy alerts (US-06-25, US-07-07).</summary>
public sealed class LinkedPatients(ISalePatients patients, IManagerOverrides overrides, IAcknowledgedAlerts prescribed)
{
    private const string Acknowledge = "patients.allergy-alerts.acknowledge";
    private const string OtherReason = "Other"; // a reason on a prescription is a text

    public async Task<Result<AllergyCheckView>> CheckAsync(SaleAccess access, Actor actor, Guid patientId, AllergyCheckInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var result = await patients.CheckAsync(access, patientId, input.MedicineIds ?? [], actor.Can("patients.medical.read"), ct);
        if (result.Check is not { } c)
        {
            return Result<AllergyCheckView>.Failure(result.Failure!.ToError());
        }

        var known = (await prescribed.FindAsync(access.OrganizationId, access.BranchId, input.PrescriptionItemIds ?? [], null, ct)).Where(a => c.Matches.Any(m => IsFor(a, m.MedicineId, m.AllergyId))).DistinctBy(Match).ToList();
        var open = c.Matches.Where(m => !known.Any(a => IsFor(a, m.MedicineId, m.AllergyId))).ToList();
        var given = (input.Acknowledgements ?? []).OfType<AllergyAcknowledgement>().ToLookup(a => (a.MedicineId, a.AllergyId));
        var chosen = open.SelectMany(m => given[(m.MedicineId, m.AllergyId)].Take(1)).ToList();
        var mayAcknowledge = actor.Can(Acknowledge);
        return Result<AllergyCheckView>.Success(new AllergyCheckView(
            c.PatientId, c.Mode, c.Matches, c.UnmatchedFreeTextAllergyCount, c.AllergyStatus, c.MedicinesWithoutIngredients, AllergyCheck.Disclaimer, mayAcknowledge,
            !mayAcknowledge && open.Count > 0 && chosen.Count == open.Count ? SaleOverrideRequest.Allergies(patientId, chosen) : null,
            [.. known.Select(a => new PrescribedAcknowledgement(a.MedicineId, a.AllergyId, a.AcknowledgedByName, a.AcknowledgedAt))]));
    }

    /// <summary>
    /// Inside the sale, before any stock is locked. After a failure the caller answers through <see cref="AnswerAsync"/>. One alert is
    /// acknowledged once: what a pharmacist acknowledged on a prescription of this sale counts for every line with the medicine,
    /// and needs no permission of the seller. The setting <c>Block</c> refuses it all the same.
    /// </summary>
    /// <param name="itemIds">The prescription items that the sale dispenses, locked.</param>
    internal async Task<Result<LinkedPatient>> LinkAsync(
        DbSession s, Actor actor, SaleAccess access, Guid patientId, IReadOnlyCollection<Guid> medicineIds, IReadOnlyList<AllergyAcknowledgement?> acknowledgements, Guid? overrideId, string mode, Guid saleId, IReadOnlyCollection<Guid> itemIds)
    {
        var known = (await prescribed.FindAsync(access.OrganizationId, access.BranchId, itemIds, s.Transaction, s.Ct)).DistinctBy(Match).ToList();
        var result = await patients.CheckForSaleAsync(
            s.Transaction!, access, patientId, medicineIds, [.. acknowledgements, .. known.Select(a => new AllergyAcknowledgement(a.MedicineId, a.AllergyId, OtherReason, a.Reason))], mode, s.Ct);
        if (result.Patient is not { } patient)
        {
            return Result<LinkedPatient>.Failure(result.Failure!.ToError());
        }

        known.RemoveAll(k => !patient.Acknowledged.Any(a => IsFor(k, a.MedicineId, a.AllergyId)));
        var atPos = patient.Acknowledged.Where(a => !known.Any(k => IsFor(k, a.MedicineId, a.AllergyId))).ToList();
        if (atPos.Count == 0 || actor.Can(Acknowledge))
        {
            return Result<LinkedPatient>.Success(new LinkedPatient(patient, atPos.Count > 0 ? actor.UserId : null, known));
        }

        var required = SaleOverrideRequest.Allergies(patientId, atPos.Select(a => new AllergyAcknowledgement(a.MedicineId, a.AllergyId, a.ReasonCode, a.ReasonText)));
        if (overrideId is not { } id)
        {
            return Result<LinkedPatient>.Failure(required.AddTo(SalesErrors.AcknowledgeNotPermitted));
        }

        var approved = await required.ConsumeAsync(overrides, s, actor, access.BranchId, id, "Sale", saleId);
        return approved.IsSuccess
            ? Result<LinkedPatient>.Success(new LinkedPatient(patient, approved.Value!.ApprovedByUserId, known))
            : Result<LinkedPatient>.Failure(approved.Error!);
    }

    /// <summary>The refusal of a sale. One that names allergies is medical data, so it is logged first, after the rollback of the sale.</summary>
    internal async Task<Error> AnswerAsync(SaleAccess access, Error refusal, CancellationToken ct)
        => refusal.Extensions?.ContainsKey("matches") == true && refusal.Extensions["patientId"] is Guid patientId
            && await patients.TryLogRefusalAsync(access, patientId, ct) is { } notLogged ? notLogged.ToError() : refusal;

    /// <summary>One acknowledgement for each match on every line with the medicine.</summary>
    internal async Task StoreAsync(DbSession s, SaleAccess access, SaleRows rows, LinkedPatient linked)
    {
        foreach (var group in linked.Patient.Acknowledged.GroupBy(a => linked.OnPrescription.FirstOrDefault(k => IsFor(k, a.MedicineId, a.AllergyId)) is { } k ? (By: k.AcknowledgedBy, At: k.AcknowledgedAt) : (By: linked.AcknowledgedBy!.Value, At: rows.Sale.CompletedAt)))
        {
            var matches = group.Select(a => linked.OnPrescription.FirstOrDefault(k => IsFor(k, a.MedicineId, a.AllergyId)) is { } k ? a with { ReasonCode = OtherReason, ReasonText = k.Reason } : a).ToList();
            await patients.AcknowledgeAsync(s.Transaction!, access, rows.Sale.Id, linked.Patient.Id, group.Key.By, group.Key.At,
                [.. rows.Lines.SelectMany(l => matches.Where(a => a.MedicineId == l.MedicineId).Select(a => new AcknowledgedLine(a, l.Id, l.PrescriptionItemId)))], s.Ct);
        }
    }

    private static (Guid MedicineId, Guid AllergyId) Match(AcknowledgedAlert alert) => (alert.MedicineId, alert.AllergyId);

    private static bool IsFor(AcknowledgedAlert alert, Guid medicineId, Guid allergyId) => Match(alert) == (medicineId, allergyId);
}
