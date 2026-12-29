using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>A medicine that the patient takes home. The dose is printed as it was registered: nothing is worded or translated here.</summary>
/// <param name="PatientName">Null for a prescription without a patient, also when one was chosen for the sale: who the medicine is for was not registered.</param>
/// <param name="InsteadOf">The prescribed medicine, when a substitute was given. The dose was written for that one, so the pharmacist has to compare it.</param>
public sealed record DispensingLabel(
    Guid ItemId, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, string? StrengthText, LabelMedicine? InsteadOf, string? Dosage, string? Frequency, string? Route, string? Instructions,
    int QuantityBaseUnits, string BaseUnitNameEn, string? BaseUnitNameAr, string PrescriptionNumber, string? PatientName);

public sealed record LabelMedicine(string NameEn, string? NameAr, string? StrengthText);

/// <summary>Everything that the web app needs to print the labels of a sale (US-08-18). It makes the layout itself, as for receipts.</summary>
/// <param name="Language"><c>ar</c>, <c>en</c> or <c>both</c>.</param>
/// <param name="DispensedOn">Business date of the sale.</param>
public sealed record DispensingLabelSheet(
    Guid SaleId, string InvoiceNumber, string Language, int WidthMm, int HeightMm, DateOnly DispensedOn, string BranchNameAr, string? BranchNameEn, string? BranchPhone, IReadOnlyList<DispensingLabel> Labels);

public sealed class DispensingLabels(Db db, IPrescribedDoses doses, ICatalogQueries catalog, IOrganizationDirectory organizations)
{
    private const int WidthMm = 50;
    private const int HeightMm = 30;

    public async Task<Result<DispensingLabelSheet>> GetAsync(Actor actor, Guid branchId, Guid saleId, string language, string endpoint, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (language is not ("ar" or "en" or "both"))
        {
            return Result<DispensingLabelSheet>.Failure(Errors.Validation(("lang", "PRESCRIPTIONS.QUERY_INVALID")));
        }

        SaleDetail? sale;
        await using (var s = await db.OpenAsync(ct))
        {
            sale = await SaleReader.FindAsync(s, actor.OrganizationId, branchId, saleId, withCosts: false);
        }

        var dispensed = sale?.Lines.Where(l => l.Prescription is not null).ToList();
        if (sale is null || dispensed!.Count == 0 || sale.Void is not null)
        {
            return Result<DispensingLabelSheet>.Failure(sale is null ? SalesErrors.SaleNotFound : dispensed!.Count == 0 ? SalesErrors.NothingDispensed : SalesErrors.VoidedNoLabels);
        }

        var query = new DispensableQuery(actor.OrganizationId, branchId, actor.UserId, actor.FullName, endpoint, actor.CorrelationId, sale.BusinessDate, WithMedicalDetail: false);
        var found = await doses.FindAsync(query, [.. dispensed.Select(l => l.Prescription!.ItemId).Distinct()], ct);
        if (found.Failure is { } failure)
        {
            return Result<DispensingLabelSheet>.Failure(new Error(failure.Code, failure.Message, Enum.Parse<ErrorKind>(failure.Kind)));
        }

        // Lines with different prices, and one item on two lines, are one medicine for the patient.
        var medicines = await catalog.GetMedicinesAsync(actor.OrganizationId, branchId, [.. dispensed.Select(l => l.MedicineId).Distinct()], null, ct);
        var branch = await organizations.GetSellerAsync(actor.OrganizationId, branchId, ct);
        return Result<DispensingLabelSheet>.Success(new DispensingLabelSheet(
            sale.Id, sale.InvoiceNumber, language, WidthMm, HeightMm, sale.BusinessDate, branch.BranchNameAr, branch.BranchNameEn, branch.Phone,
            [.. dispensed.GroupBy(l => (l.Prescription!.ItemId, l.MedicineId)).Select(g =>
            {
                var (line, dose) = (g.First(), found.Doses[g.Key.ItemId]);
                return new DispensingLabel(
                    g.Key.ItemId, line.MedicineId, line.MedicineNameEn, line.MedicineNameAr, medicines[line.MedicineId].StrengthText,
                    dose.MedicineId == line.MedicineId ? null : new LabelMedicine(dose.MedicineNameEn, dose.MedicineNameAr, dose.StrengthText),
                    dose.Dosage, dose.Frequency, dose.Route, dose.Instructions, g.Sum(l => l.QuantityBaseUnits), line.BaseUnitNameEn, line.BaseUnitNameAr, dose.PrescriptionNumber, dose.PatientId is null ? null : sale.Patient?.FullName);
            })]));
    }
}
