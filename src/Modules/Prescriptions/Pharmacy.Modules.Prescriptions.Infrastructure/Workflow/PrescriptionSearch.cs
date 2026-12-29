using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

/// <summary>Filters of the list. Dates are whole days, both ends included; the created dates are days of the branch.</summary>
public sealed record PrescriptionQuery(
    string? Status, DateOnly? DateFrom, DateOnly? DateTo, DateOnly? CreatedFrom, DateOnly? CreatedTo, Guid? PatientId, Guid? PrescriberId, string? Number, bool? HasRemaining, string? Sort, int? Page, int? PageSize);

/// <summary>What a list may show (FR-08-021): nothing about the medicines, so reading it needs no access log, unless it is the list of one patient.</summary>
/// <param name="RemainingItemCount">Items that are not completely dispensed, unresolved ones included.</param>
public sealed record PrescriptionListItem(
    Guid Id, Guid BranchId, string Number, DateOnly PrescriptionDate, string Status, Guid? PatientId, string? PatientName, string PrescriberName, long ItemCount, long RemainingItemCount);

/// <summary>Lists prescriptions of a branch (US-08-09) and of a patient (US-07-11).</summary>
public sealed class PrescriptionSearch(Db db, IPatientDirectory patients, IMedicalAccessLog accessLog)
{
    private static readonly Error PatientNotFound = new("PATIENTS.NOT_FOUND", "The patient was not found.", ErrorKind.NotFound);

    private static readonly Error MedicalDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to see the prescriptions of one patient.", ErrorKind.Forbidden);

    private static readonly Dictionary<string, string> Sorts = new(StringComparer.Ordinal)
    {
        ["prescriptionDate"] = "p.prescription_date, p.id",
        ["-prescriptionDate"] = "p.prescription_date DESC, p.id DESC",
        ["createdAt"] = "p.created_at, p.id",
        ["-createdAt"] = "p.created_at DESC, p.id DESC",
        ["number"] = "p.number, p.id",
    };

    /// <summary>With the filter for one patient it is the same as <see cref="OfPatientAsync"/>, so it follows the same rules.</summary>
    public Task<Result<Page<PrescriptionListItem>>> OfBranchAsync(Actor actor, Guid branchId, string endpoint, PrescriptionQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        IReadOnlyList<ActorBranch> branch = [.. actor.Branches.Where(b => b.Id == branchId)];
        return query.PatientId is { } patientId ? FindOfPatientAsync(actor, branch, branchId, endpoint, patientId, query, ct) : FindAsync(actor, branch, query, null, ct);
    }

    /// <summary>Only from the branches of the user; nothing tells that there are others (FR-08-025).</summary>
    public Task<Result<Page<PrescriptionListItem>>> OfPatientAsync(Actor actor, Guid? branchId, string endpoint, Guid patientId, PrescriptionQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        return FindOfPatientAsync(actor, actor.Branches, branchId, endpoint, patientId, query with { PatientId = patientId }, ct);
    }

    /// <summary>
    /// All prescriptions of one person are medical data, so the user needs the permission to read it and the answer is logged, also an
    /// empty one; without the entry there is none (FR-07-017, FR-07-018).
    /// </summary>
    private async Task<Result<Page<PrescriptionListItem>>> FindOfPatientAsync(
        Actor actor, IReadOnlyList<ActorBranch> branches, Guid? branchId, string endpoint, Guid patientId, PrescriptionQuery query, CancellationToken ct)
    {
        if (!actor.Can("patients.medical.read"))
        {
            return Result<Page<PrescriptionListItem>>.Failure(MedicalDenied);
        }

        // All records of the person, because a merge changes no prescription (US-07-15).
        var records = await patients.RecordsOfAsync(actor.OrganizationId, patientId, null, ct);
        if (records.Count == 0)
        {
            return Result<Page<PrescriptionListItem>>.Failure(PatientNotFound);
        }

        var page = await FindAsync(actor, branches, query, [.. records], ct);
        return page.IsSuccess
            ? await db.TransactAsync(async s => await accessLog.TryRecordAsync(s.Transaction!, new MedicalDataAccess(actor.OrganizationId, branchId, records[0], actor.UserId, actor.FullName, endpoint, actor.CorrelationId), ct)
                ? page
                : Result<Page<PrescriptionListItem>>.Failure(PrescriptionErrors.AccessLogUnavailable), ct)
            : page;
    }

    private async Task<Result<Page<PrescriptionListItem>>> FindAsync(Actor actor, IReadOnlyList<ActorBranch> branches, PrescriptionQuery query, Guid[]? ofPatient, CancellationToken ct)
    {
        var paging = Paging.From(query.Page, query.PageSize);
        if (!paging.IsSuccess)
        {
            return Result<Page<PrescriptionListItem>>.Failure(paging.Error!);
        }

        const string Invalid = "PRESCRIPTIONS.QUERY_INVALID";
        var errors = new FieldErrors();
        errors.AddIf(query.Status is not null && !PrescriptionStatus.All.Contains(query.Status), "status", Invalid);
        errors.AddIf(query.DateFrom > query.DateTo, "dateFrom", Invalid);
        errors.AddIf(query.CreatedFrom > query.CreatedTo, "createdFrom", Invalid);
        errors.AddIf(!Sorts.TryGetValue(query.Sort ?? "-prescriptionDate", out var sort), "sort", Invalid);
        if (errors.ToError() is { } error)
        {
            return Result<Page<PrescriptionListItem>>.Failure(error);
        }

        const string where = """
             FROM prescriptions.prescriptions p
            WHERE p.organization_id = @o AND p.branch_id = ANY (@branches)
              AND (@status::text IS NULL OR p.status = @status)
              AND (@from::date IS NULL OR p.prescription_date >= @from)
              AND (@to::date IS NULL OR p.prescription_date <= @to)
              AND (@createdFrom::date IS NULL OR p.created_at >= @createdFrom::date::timestamp AT TIME ZONE @zone)
              AND (@createdTo::date IS NULL OR p.created_at < (@createdTo::date + 1)::timestamp AT TIME ZONE @zone)
              AND (@patients::uuid[] IS NULL OR p.patient_id = ANY(@patients))
              AND (@prescriber::uuid IS NULL OR p.prescriber_id = @prescriber)
              AND (@number::text IS NULL OR p.number = @number)
              AND (@remaining::boolean IS NULL OR @remaining = EXISTS (SELECT 1 FROM prescriptions.prescription_items i
                    WHERE i.organization_id = p.organization_id AND i.prescription_id = p.id AND NOT i.is_removed AND i.remaining_quantity_base_units IS DISTINCT FROM 0))
            """;
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("branches", branches.Select(b => b.Id).ToArray()), ("zone", branches.Select(b => b.TimeZone).FirstOrDefault() ?? "UTC"),
            ("status", query.Status), ("from", query.DateFrom), ("to", query.DateTo), ("createdFrom", query.CreatedFrom), ("createdTo", query.CreatedTo),
            ("patients", ofPatient), ("prescriber", query.PrescriberId), ("number", Text.Clean(query.Number)), ("remaining", query.HasRemaining),
        ];

        long total;
        List<PrescriptionListItem> items;
        await using (var s = await db.OpenAsync(ct))
        {
            total = await s.ScalarAsync<long>("SELECT count(*)" + where, parameters);
            items = await s.QueryAsync($"""
                SELECT p.*, items.total, items.remaining FROM (
                    SELECT p.id, p.branch_id, p.number, p.prescription_date, p.status, p.patient_id, p.prescriber_name_snapshot, p.created_at
                    {where} ORDER BY {sort} LIMIT @limit OFFSET @offset) p
                CROSS JOIN LATERAL (
                    SELECT count(*) AS total, count(*) FILTER (WHERE i.remaining_quantity_base_units IS DISTINCT FROM 0) AS remaining
                    FROM prescriptions.prescription_items i WHERE i.organization_id = @o AND i.prescription_id = p.id AND NOT i.is_removed) items
                ORDER BY {sort}
                """, r => new PrescriptionListItem(r.Get<Guid>("id"), r.Get<Guid>("branch_id"), r.Get<string>("number")!, r.Get<DateOnly>("prescription_date"), r.Get<string>("status")!,
                    r.Get<Guid?>("patient_id"), null, r.Get<string>("prescriber_name_snapshot")!, r.Get<long>("total"), r.Get<long>("remaining")),
                [.. parameters, ("limit", paging.Value!.Size), ("offset", paging.Value.Offset)]);
        }

        var names = await patients.FindAsync(actor.OrganizationId, [.. items.Select(i => i.PatientId).OfType<Guid>().Distinct()], null, ct);
        return Result<Page<PrescriptionListItem>>.Success(new Page<PrescriptionListItem>(
            [.. items.Select(i => i.PatientId is { } id && names.TryGetValue(id, out var patient) ? i with { PatientId = patient.Id, PatientName = patient.FullName } : i)], paging.Value.Number, paging.Value.Size, total));
    }
}
