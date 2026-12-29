using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <param name="From">First business date. Without dates the whole history is read.</param>
/// <param name="To">Last business date; today when only <paramref name="From"/> is given.</param>
/// <param name="IncludeVoided">Only for the medication history; the purchase history always shows voided sales with their status.</param>
public sealed record PatientHistoryQuery(DateOnly? From, DateOnly? To, bool? IncludeVoided, int? Page, int? PageSize);

/// <summary>A medicine that the patient bought, with the names of that day.</summary>
/// <param name="ReturnedQuantityBaseUnits">Of completed returns. A line that was returned completely stays in the history.</param>
/// <param name="PrescriptionId">Null for a sale without a prescription.</param>
public sealed record MedicationLine(
    Guid Id, Guid MedicineId, string MedicineNameEn, string? MedicineNameAr, int QuantityBaseUnits, int ReturnedQuantityBaseUnits, string BaseUnitNameEn, string? BaseUnitNameAr, DateOnly Date, DateTimeOffset SoldAt,
    Guid BranchId, string? BranchName, Guid SaleId, string SaleNumber, bool IsVoided, Guid? PrescriptionId, string? PrescriptionNumber);

/// <summary>A sale to the patient. It says nothing about the medicines, so it is no medical data.</summary>
public sealed record PurchaseLine(Guid Id, string SaleNumber, DateOnly Date, Guid BranchId, string? BranchName, decimal TotalAmount, string Status);

/// <summary>
/// What a patient received (US-07-10). It is derived from the sales and never stored on its own. Here and not in the Patients
/// module, because that one may not call Sales.
/// </summary>
public sealed class PatientHistory(Db db, TimeProvider clock, IPatientDirectory patients, IMedicalAccessLog accessLog, IPrescriptionItems prescriptions, IBranchDirectory branches)
{
    private const int MaxYears = 5;
    private static readonly Error PatientNotFound = new("PATIENTS.NOT_FOUND", "The patient was not found.", ErrorKind.NotFound);
    private static readonly Error NotLogged = new("PATIENTS.ACCESS_LOG_UNAVAILABLE", "Medical data cannot be shown because the access could not be recorded.", ErrorKind.Unavailable);

    /// <summary>What completed returns took back of the sale line <c>l</c>.</summary>
    internal const string ReturnedQuantity = """
        (SELECT COALESCE(sum(n.quantity_base_units), 0)::integer FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.organization_id = n.organization_id AND t.id = n.sales_return_id
            WHERE n.organization_id = l.organization_id AND n.sale_line_id = l.id AND t.status = 'Completed')
        """;

    private const string Where = """
         WHERE s.organization_id = @o AND s.patient_id = ANY(@p) AND (@from::date IS NULL OR s.business_date >= @from) AND (@to::date IS NULL OR s.business_date <= @to)
        """;

    /// <summary>From all branches of the organization (OD-07-04). Logged; without the entry nothing is returned.</summary>
    public async Task<Result<Page<MedicationLine>>> MedicationsAsync(Actor actor, Guid? branchId, string endpoint, Guid patientId, PatientHistoryQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var asked = await CheckAsync(actor, patientId, query, ct);
        if (!asked.IsSuccess)
        {
            return Result<Page<MedicationLine>>.Failure(asked.Error!);
        }

        const string from = " FROM sales.sale_lines l JOIN sales.sales s ON s.organization_id = l.organization_id AND s.id = l.sale_id" + Where + " AND (@voided OR s.status <> 'Voided')";
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("p", asked.Value!.Patients), ("from", query.From), ("to", query.To), ("voided", query.IncludeVoided ?? false)];
        long total;
        List<(MedicationLine Line, Guid? Item)> rows;
        await using (var s = await db.OpenAsync(ct))
        {
            total = await s.ScalarAsync<long>("SELECT count(*)" + from, parameters);
            rows = await s.QueryAsync($"""
                SELECT l.id, l.medicine_id, l.medicine_name_en, l.medicine_name_ar, l.quantity_base_units, l.base_unit_name_en, l.base_unit_name_ar, l.prescription_item_id, l.prescription_number,
                    s.business_date, s.completed_at, s.branch_id, s.id AS sale_id, s.invoice_number, s.status,
                    {ReturnedQuantity} AS returned
                {from} ORDER BY s.completed_at DESC, s.id, l.line_number LIMIT @limit OFFSET @offset
                """, r => (new MedicationLine(r.Get<Guid>("id"), r.Get<Guid>("medicine_id"), r.Get<string>("medicine_name_en")!, r.Get<string>("medicine_name_ar"), r.Get<int>("quantity_base_units"), r.Get<int>("returned"),
                    r.Get<string>("base_unit_name_en")!, r.Get<string>("base_unit_name_ar"), r.Get<DateOnly>("business_date"), r.Get<DateTimeOffset>("completed_at"), r.Get<Guid>("branch_id"), null, r.Get<Guid>("sale_id"),
                    r.Get<string>("invoice_number")!, r.Get<string>("status") == "Voided", null, r.Get<string>("prescription_number")), r.Get<Guid?>("prescription_item_id")),
                [.. parameters, ("limit", asked.Value!.Paging.Size), ("offset", asked.Value.Paging.Offset)]);
        }

        var prescriptionOf = await prescriptions.FindPrescriptionsAsync(actor.OrganizationId, [.. rows.Select(r => r.Item).OfType<Guid>().Distinct()], ct);
        var names = await BranchNamesAsync(actor, ct);
        var page = new Page<MedicationLine>([.. rows.Select(r => r.Line with
        {
            BranchName = names.GetValueOrDefault(r.Line.BranchId),
            PrescriptionId = r.Item is { } item && prescriptionOf.TryGetValue(item, out var prescription) ? prescription : null,
        })], asked.Value.Paging.Number, asked.Value.Paging.Size, total);

        var access = new MedicalDataAccess(actor.OrganizationId, branchId, asked.Value.Patients[0], actor.UserId, actor.FullName, endpoint, actor.CorrelationId, MedicalDataCategory.MedicationHistory);
        return await db.TransactAsync(async s => await accessLog.TryRecordAsync(s.Transaction!, access, ct) ? Result<Page<MedicationLine>>.Success(page) : Result<Page<MedicationLine>>.Failure(NotLogged), ct);
    }

    /// <summary>Only from the branches of the user.</summary>
    public async Task<Result<Page<PurchaseLine>>> PurchasesAsync(Actor actor, Guid patientId, PatientHistoryQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var asked = await CheckAsync(actor, patientId, query, ct);
        if (!asked.IsSuccess)
        {
            return Result<Page<PurchaseLine>>.Failure(asked.Error!);
        }

        const string from = " FROM sales.sales s" + Where + " AND (@all OR s.branch_id = ANY (@branches))";
        (string, object?)[] parameters = [("o", actor.OrganizationId), ("p", asked.Value!.Patients), ("from", query.From), ("to", query.To), ("all", actor.AllBranches), ("branches", actor.Branches.Select(b => b.Id).ToArray())];
        var names = await BranchNamesAsync(actor, ct);
        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*)" + from, parameters);
        var items = await s.QueryAsync($"SELECT s.id, s.invoice_number, s.business_date, s.branch_id, s.total_amount, s.status {from} ORDER BY s.completed_at DESC, s.id LIMIT @limit OFFSET @offset",
            r => new PurchaseLine(r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateOnly>(2), r.GetGuid(3), names.GetValueOrDefault(r.GetGuid(3)), r.GetDecimal(4), r.GetString(5)),
            [.. parameters, ("limit", asked.Value!.Paging.Size), ("offset", asked.Value.Paging.Offset)]);
        return Result<Page<PurchaseLine>>.Success(new Page<PurchaseLine>(items, asked.Value.Paging.Number, asked.Value.Paging.Size, total));
    }

    /// <param name="Patients">The patient and everybody merged into them; sales keep the id they were completed with (US-07-15-AC2).</param>
    private sealed record Asked(Paging Paging, Guid[] Patients);

    private async Task<Result<Asked>> CheckAsync(Actor actor, Guid patientId, PatientHistoryQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var to = query.To ?? new BusinessCalendar(clock).BusinessDateNow(actor.Branches.FirstOrDefault(b => b.IsDefault)?.TimeZone ?? "Africa/Cairo");
        if (query.From is { } from && (from > to || from < to.AddYears(-MaxYears)))
        {
            return Result<Asked>.Failure(Errors.Validation(("from", "COMMON.DATE_RANGE_INVALID")));
        }

        var paging = Paging.From(query.Page, query.PageSize);
        if (!paging.IsSuccess)
        {
            return Result<Asked>.Failure(paging.Error!);
        }

        var records = await patients.RecordsOfAsync(actor.OrganizationId, patientId, null, ct);
        return records.Count > 0 ? Result<Asked>.Success(new Asked(paging.Value!, [.. records])) : Result<Asked>.Failure(PatientNotFound);
    }

    private async Task<Dictionary<Guid, string>> BranchNamesAsync(Actor actor, CancellationToken ct) => (await branches.ListAsync(actor.OrganizationId, ct)).ToDictionary(b => b.Id, b => b.Name);
}
