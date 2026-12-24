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

/// <summary>What a list may show (FR-08-021): nothing about the medicines, so reading it needs no access log.</summary>
/// <param name="RemainingItemCount">Items that are not completely dispensed, unresolved ones included.</param>
public sealed record PrescriptionListItem(
    Guid Id, Guid BranchId, string Number, DateOnly PrescriptionDate, string Status, Guid? PatientId, string? PatientName, string PrescriberName, long ItemCount, long RemainingItemCount);

/// <summary>Lists prescriptions of a branch and of a patient (US-08-09).</summary>
public sealed class PrescriptionSearch(Db db, IPatientDirectory patients)
{
    private static readonly Error PatientNotFound = new("PATIENTS.NOT_FOUND", "The patient was not found.", ErrorKind.NotFound);

    private static readonly Dictionary<string, string> Sorts = new(StringComparer.Ordinal)
    {
        ["prescriptionDate"] = "p.prescription_date, p.id",
        ["-prescriptionDate"] = "p.prescription_date DESC, p.id DESC",
        ["createdAt"] = "p.created_at, p.id",
        ["-createdAt"] = "p.created_at DESC, p.id DESC",
        ["number"] = "p.number, p.id",
    };

    public Task<Result<Page<PrescriptionListItem>>> OfBranchAsync(Actor actor, Guid branchId, PrescriptionQuery query, CancellationToken ct)
        => FindAsync(actor, [.. actor.Branches.Where(b => b.Id == branchId)], query, ct);

    /// <summary>Only from the branches of the user; nothing tells that there are others (FR-08-025).</summary>
    public async Task<Result<Page<PrescriptionListItem>>> OfPatientAsync(Actor actor, Guid patientId, PrescriptionQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(query);
        return (await patients.FindAsync(actor.OrganizationId, [patientId], null, ct)).ContainsKey(patientId)
            ? await FindAsync(actor, actor.Branches, query with { PatientId = patientId }, ct)
            : Result<Page<PrescriptionListItem>>.Failure(PatientNotFound);
    }

    private async Task<Result<Page<PrescriptionListItem>>> FindAsync(Actor actor, IReadOnlyList<ActorBranch> branches, PrescriptionQuery query, CancellationToken ct)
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
              AND (@patient::uuid IS NULL OR p.patient_id = @patient)
              AND (@prescriber::uuid IS NULL OR p.prescriber_id = @prescriber)
              AND (@number::text IS NULL OR p.number = @number)
              AND (@remaining::boolean IS NULL OR @remaining = EXISTS (SELECT 1 FROM prescriptions.prescription_items i
                    WHERE i.organization_id = p.organization_id AND i.prescription_id = p.id AND NOT i.is_removed AND i.remaining_quantity_base_units IS DISTINCT FROM 0))
            """;
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("branches", branches.Select(b => b.Id).ToArray()), ("zone", branches.Select(b => b.TimeZone).FirstOrDefault() ?? "UTC"),
            ("status", query.Status), ("from", query.DateFrom), ("to", query.DateTo), ("createdFrom", query.CreatedFrom), ("createdTo", query.CreatedTo),
            ("patient", query.PatientId), ("prescriber", query.PrescriberId), ("number", Text.Clean(query.Number)), ("remaining", query.HasRemaining),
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
            [.. items.Select(i => i with { PatientName = i.PatientId is { } id ? names.GetValueOrDefault(id)?.FullName : null })], paging.Value.Number, paging.Value.Size, total));
    }
}
