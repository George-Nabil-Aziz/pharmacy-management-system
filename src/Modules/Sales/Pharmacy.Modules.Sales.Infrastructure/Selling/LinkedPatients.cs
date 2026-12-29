using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <param name="Acknowledgements">What was chosen so far. With one for every match the answer tells which approval the sale needs.</param>
public sealed record AllergyCheckInput(IReadOnlyList<Guid>? MedicineIds, IReadOnlyList<AllergyAcknowledgement?>? Acknowledgements);

/// <param name="CanAcknowledge">False: somebody with the permission must approve with their own credentials (BR-07-011).</param>
/// <param name="RequiredOverride">What to send to <c>POST /branches/{branchId}/auth/override</c>; null while a match has no acknowledgement or when none is needed.</param>
public sealed record AllergyCheckView(
    Guid PatientId, string Mode, IReadOnlyList<AllergyMatch> Matches, int UnmatchedFreeTextAllergyCount, string AllergyStatus, IReadOnlyList<Guid> MedicinesWithoutIngredients, string Disclaimer,
    bool CanAcknowledge, SaleOverrideRequest? RequiredOverride);

/// <summary>The patient of a sale with somebody who answers for the allergy alerts.</summary>
/// <param name="AcknowledgedBy">Null when no medicine matches an allergy.</param>
internal sealed record LinkedPatient(SalePatient Patient, Guid? AcknowledgedBy);

/// <summary>Links a patient to a sale and makes sure that somebody who may do so acknowledged the allergy alerts (US-06-25, US-07-07).</summary>
public sealed class LinkedPatients(ISalePatients patients, IManagerOverrides overrides)
{
    private const string Acknowledge = "patients.allergy-alerts.acknowledge";

    public async Task<Result<AllergyCheckView>> CheckAsync(SaleAccess access, Actor actor, Guid patientId, AllergyCheckInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var result = await patients.CheckAsync(access, patientId, input.MedicineIds ?? [], actor.Can("patients.medical.read"), ct);
        if (result.Check is not { } c)
        {
            return Result<AllergyCheckView>.Failure(result.Failure!.ToError());
        }

        var given = (input.Acknowledgements ?? []).OfType<AllergyAcknowledgement>().ToLookup(a => (a.MedicineId, a.AllergyId));
        var chosen = c.Matches.SelectMany(m => given[(m.MedicineId, m.AllergyId)].Take(1)).ToList();
        var mayAcknowledge = actor.Can(Acknowledge);
        return Result<AllergyCheckView>.Success(new AllergyCheckView(
            c.PatientId, c.Mode, c.Matches, c.UnmatchedFreeTextAllergyCount, c.AllergyStatus, c.MedicinesWithoutIngredients, AllergyCheck.Disclaimer, mayAcknowledge,
            !mayAcknowledge && c.Matches.Count > 0 && chosen.Count == c.Matches.Count ? SaleOverrideRequest.Allergies(c.PatientId, chosen) : null));
    }

    /// <summary>Inside the sale, before any stock is locked. After a failure the caller answers through <see cref="AnswerAsync"/>.</summary>
    internal async Task<Result<LinkedPatient>> LinkAsync(
        DbSession s, Actor actor, SaleAccess access, Guid patientId, IReadOnlyCollection<Guid> medicineIds, IReadOnlyList<AllergyAcknowledgement?> acknowledgements, Guid? overrideId, string mode, Guid saleId)
    {
        var result = await patients.CheckForSaleAsync(s.Transaction!, access, patientId, medicineIds, acknowledgements, mode, s.Ct);
        if (result.Patient is not { } patient)
        {
            return Result<LinkedPatient>.Failure(result.Failure!.ToError());
        }

        if (patient.Acknowledged.Count == 0 || actor.Can(Acknowledge))
        {
            return Result<LinkedPatient>.Success(new LinkedPatient(patient, patient.Acknowledged.Count > 0 ? actor.UserId : null));
        }

        var required = SaleOverrideRequest.Allergies(patientId, patient.Acknowledged.Select(a => new AllergyAcknowledgement(a.MedicineId, a.AllergyId, a.ReasonCode, a.ReasonText)));
        if (overrideId is not { } id)
        {
            return Result<LinkedPatient>.Failure(required.AddTo(SalesErrors.AcknowledgeNotPermitted));
        }

        var approved = await required.ConsumeAsync(overrides, s, actor, access.BranchId, id, "Sale", saleId);
        return approved.IsSuccess
            ? Result<LinkedPatient>.Success(new LinkedPatient(patient, approved.Value!.ApprovedByUserId))
            : Result<LinkedPatient>.Failure(approved.Error!);
    }

    /// <summary>The refusal of a sale. One that names allergies is medical data, so it is logged first, after the rollback of the sale.</summary>
    internal async Task<Error> AnswerAsync(SaleAccess access, Error refusal, CancellationToken ct)
        => refusal.Extensions?.ContainsKey("matches") == true && refusal.Extensions["patientId"] is Guid patientId
            && await patients.TryLogRefusalAsync(access, patientId, ct) is { } notLogged ? notLogged.ToError() : refusal;

    /// <summary>One acknowledgement for each match on every line with the medicine.</summary>
    internal async Task StoreAsync(DbSession s, SaleAccess access, SaleRows rows, LinkedPatient linked)
    {
        if (linked.AcknowledgedBy is { } acknowledgedBy)
        {
            await patients.AcknowledgeAsync(s.Transaction!, access, rows.Sale.Id, linked.Patient.Id, acknowledgedBy, rows.Sale.CompletedAt,
                [.. rows.Lines.SelectMany(l => linked.Patient.Acknowledged.Where(a => a.MedicineId == l.MedicineId).Select(a => new AcknowledgedLine(a, l.Id, l.PrescriptionItemId)))], s.Ct);
        }
    }
}
