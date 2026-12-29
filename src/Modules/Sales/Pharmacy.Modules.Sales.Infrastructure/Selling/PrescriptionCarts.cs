using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <param name="Medicine">With price and stock, ready for the cart. Null when the medicine is no longer sold.</param>
/// <param name="ApprovedSubstitutes">Always empty until substitution exists (US-08-16).</param>
/// <param name="Suggested">Null when nothing remains or nothing is in stock.</param>
public sealed record DispensingItem(
    Guid ItemId, int LineNo, Guid MedicineId, string? Dosage, string? Frequency, string? Instructions, int PrescribedQuantityBaseUnits, int DispensedQuantityBaseUnits, int RemainingQuantityBaseUnits,
    bool IsPrescriptionOnly, bool IsControlled, PosMedicine? Medicine, DispensingSuggestion? Suggested, IReadOnlyList<Guid> ApprovedSubstitutes);

/// <param name="Alerts">Allergies of the patient that concern the items, also acknowledged ones (US-08-17). The cart asks <c>allergy-checks</c> again, because it can hold more medicines.</param>
/// <param name="AllergyCheck"><c>Checked</c>, <c>NoPatient</c> or <c>Unavailable</c>.</param>
public sealed record DispensingCart(
    Guid PrescriptionId, string Number, string Status, Guid? PatientId, string? PatientName, string PrescriberName, DateOnly ExpiresOn, IReadOnlyList<DispensingItem> Items, IReadOnlyList<PrescriptionAlert> Alerts, string AllergyCheck);

/// <summary>Loads what remains of a prescription into the POS (US-06-26-AC1, US-08-12-AC1).</summary>
public sealed class PrescriptionCarts(IDispensablePrescriptions prescriptions, PosMedicines medicines, TimeProvider clock)
{
    public async Task<Result<DispensingCart>> GetAsync(Actor actor, Guid branchId, Guid prescriptionId, string endpoint, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        var found = await prescriptions.GetAsync(new DispensableQuery(actor.OrganizationId, branchId, actor.UserId, actor.FullName, endpoint, actor.CorrelationId, today, actor.Can("patients.medical.read")), prescriptionId, ct);
        if (found.Prescription is not { } p)
        {
            var failure = found.Failure!;
            return Result<DispensingCart>.Failure(new Error(failure.Code, failure.Message, Enum.Parse<ErrorKind>(failure.Kind)));
        }

        var stock = await medicines.FindAsync(actor, branchId, [.. p.Items.Select(i => i.MedicineId).Distinct()], ct);
        return Result<DispensingCart>.Success(new DispensingCart(p.Id, p.Number, p.Status, p.PatientId, p.PatientName, p.PrescriberName, p.ExpiresOn, [.. p.Items.Select(i =>
        {
            var medicine = stock.GetValueOrDefault(i.MedicineId);
            return new DispensingItem(
                i.ItemId, i.LineNo, i.MedicineId, i.Dosage, i.Frequency, i.Instructions, i.PrescribedQuantityBaseUnits, i.DispensedQuantityBaseUnits, i.RemainingQuantityBaseUnits,
                medicine?.RequiresPrescription ?? false, medicine?.IsControlled ?? false, medicine,
                medicine is null ? null : DispensingSuggestion.Of(i.RemainingQuantityBaseUnits, medicine.SellableQuantity, medicine.PackSize, medicine.AllowSplitPack), []);
        })], p.Alerts.Alerts, p.Alerts.Status));
    }
}
