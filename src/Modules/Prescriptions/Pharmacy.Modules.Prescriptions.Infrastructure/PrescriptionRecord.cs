using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;
using Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;
using Pharmacy.Modules.Prescriptions.Infrastructure.Registration;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <summary>A prescription that is locked for a change, and the ways to change its status.</summary>
internal sealed record PrescriptionRecord(Guid Id, string Status, Guid? PatientId, Guid PrescriberId, DateOnly PrescriptionDate, int ValidityDays, DateOnly ExpiresOn, string? Notes, int RefillsAllowed, int RefillsUsed, string ETag)
{
    /// <summary>
    /// Locks the prescription until the end of the transaction. Every change of a prescription or of its items starts here,
    /// so changes of one prescription run one after the other. Another branch's prescription does not exist (SPEC-08 §11.2).
    /// </summary>
    public static async Task<Result<PrescriptionRecord>> LockAsync(DbSession s, BranchAccess access, Guid id, string? ifMatch)
    {
        var record = await s.FirstAsync("""
            SELECT id, status, patient_id, prescriber_id, prescription_date, validity_days, expires_on, notes, refills_allowed, refills_used, xmin::text AS etag
            FROM prescriptions.prescriptions WHERE organization_id = @o AND branch_id = @b AND id = @id FOR NO KEY UPDATE
            """, Map, ("o", access.Actor.OrganizationId), ("b", access.BranchId), ("id", id));
        return record is null ? Result<PrescriptionRecord>.Failure(PrescriptionErrors.NotFound)
            : ifMatch is not null && record.ETag != ifMatch ? Result<PrescriptionRecord>.Failure(Errors.Concurrency)
            : Result<PrescriptionRecord>.Success(record);
    }

    public HeaderInput Header() => new(PatientId, PrescriberId, PrescriptionDate, Notes, RefillsAllowed);

    /// <summary>Null when header and items may change (FR-08-007).</summary>
    public Error? CheckEditable()
        => PrescriptionStatus.CanEdit(Status) ? null
            : PrescriptionStatus.IsDispensed(Status) ? PrescriptionErrors.ImmutableAfterDispensing
            : PrescriptionErrors.InvalidStatus;

    /// <summary>To call with every edit: it renews the ETag, and a verified prescription has to be verified again.</summary>
    public async Task MarkEditedAsync(DbSession s, BranchAccess access, DateTimeOffset now)
    {
        await s.ExecuteAsync("""
            UPDATE prescriptions.prescriptions SET updated_at = @now, updated_by = @u,
                status = CASE status WHEN 'Verified' THEN 'PendingVerification' ELSE status END,
                verified_by = NULL, verified_at = NULL, checklist_version = NULL, checklist_acknowledgements = NULL
            WHERE organization_id = @o AND id = @id
            """, ("now", now), ("u", access.Actor.UserId), ("o", access.Actor.OrganizationId), ("id", Id));
        await ItemBalances.EndAsync(s, access.Actor.OrganizationId, "prescription_id", Id, now); // it was a decision about the prescription as it was
        if (Status == PrescriptionStatus.Verified)
        {
            await AddHistoryAsync(s, access, Id, Status, PrescriptionStatus.PendingVerification, "Edited after verification", now);
        }
    }

    public static Task AddHistoryAsync(DbSession s, BranchAccess access, Guid prescriptionId, string? from, string to, string? reason, DateTimeOffset now)
        => AddHistoryAsync(s, access.Actor.OrganizationId, access.BranchId, access.Actor.UserId, access.Actor.FullName, prescriptionId, from, to, reason, now);

    public static Task AddHistoryAsync(DbSession s, DispensingContext sale, Guid prescriptionId, string from, string to, string reason)
        => AddHistoryAsync(s, sale.OrganizationId, sale.BranchId, sale.UserId, sale.UserName, prescriptionId, from, to, reason, sale.At);

    private static Task<int> AddHistoryAsync(DbSession s, Guid organizationId, Guid branchId, Guid userId, string userName, Guid prescriptionId, string? from, string to, string? reason, DateTimeOffset now)
        => s.ExecuteAsync("""
            INSERT INTO prescriptions.prescription_status_history (id, organization_id, branch_id, prescription_id, from_status, to_status, changed_by, changed_by_name, changed_at, reason)
            VALUES (@id, @o, @b, @p, @from, @to, @u, @name, @now, @reason)
            """, ("id", Guid.CreateVersion7()), ("o", organizationId), ("b", branchId), ("p", prescriptionId), ("from", from), ("to", to),
            ("u", userId), ("name", userName), ("now", now), ("reason", reason));

    private static PrescriptionRecord Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<string>("status")!, r.Get<Guid?>("patient_id"), r.Get<Guid>("prescriber_id"),
        r.Get<DateOnly>("prescription_date"), r.Get<int>("validity_days"), r.Get<DateOnly>("expires_on"), r.Get<string>("notes"), r.Get<int>("refills_allowed"), r.Get<int>("refills_used"), r.ETag());
}
