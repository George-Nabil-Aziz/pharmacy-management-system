using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <summary>Runs a change of one prescription: locks it, applies the change and answers with the result, in one transaction.</summary>
public sealed class PrescriptionChanges(Db db, PrescriptionReader reader)
{
    internal Task<Result<PrescriptionView>> RunAsync(BranchAccess access, Guid id, string ifMatch, Func<DbSession, PrescriptionRecord, Task<Error?>> change, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var prescription = await PrescriptionRecord.LockAsync(s, access, id, ifMatch);
            var error = prescription.IsSuccess ? await change(s, prescription.Value!) : prescription.Error;
            return error is null ? await reader.ReadAsync(s, access, id) : Result<PrescriptionView>.Failure(error);
        }, ct);

    /// <summary>Like <see cref="RunAsync"/> for header and items, which are final after the first dispensing.</summary>
    internal Task<Result<PrescriptionView>> EditAsync(BranchAccess access, Guid id, string ifMatch, Func<DbSession, PrescriptionRecord, Task<Error?>> change, CancellationToken ct)
        => RunAsync(access, id, ifMatch, async (s, prescription) => prescription.CheckEditable() ?? (await WasDispensedAsync(s, access, id) ? PrescriptionErrors.ImmutableAfterDispensing : await change(s, prescription)), ct);

    /// <summary>Also when every dispensing was reversed by a void: its records and the controlled register refer to the patient and the items.</summary>
    private static Task<bool> WasDispensedAsync(DbSession s, BranchAccess access, Guid id)
        => s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM prescriptions.dispensing_records WHERE organization_id = @o AND prescription_id = @p)", ("o", access.Actor.OrganizationId), ("p", id));

    /// <summary>The audit names the changed fields but never holds their values: they are medical data.</summary>
    internal static Task AuditAsync(DbSession s, BranchAccess access, Guid id, IEnumerable<string> changedFields, Guid? itemId = null)
        => s.AuditAsync(access.Actor, "PRESCRIPTIONS.UPDATED", "Prescription", id, after: new { itemId, changedFields }, branchId: access.BranchId);
}
