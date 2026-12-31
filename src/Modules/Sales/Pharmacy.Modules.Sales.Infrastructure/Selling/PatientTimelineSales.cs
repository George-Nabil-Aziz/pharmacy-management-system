using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Patients.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>Sales in the timeline of a patient (US-07-12), without their lines, for whoever may see sales as in the purchase history.</summary>
public sealed class PatientTimelineSales : IPatientTimelineSource
{
    public string Permission => "sales.sales.read";

    public IReadOnlyCollection<string> Types { get; } = [TimelineTypes.Sale];

    public async Task<IReadOnlyList<TimelineEvent>> ReadAsync(DbTransaction transaction, TimelineRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await DbSession.Join(transaction, cancellationToken).QueryAsync("""
            SELECT id, completed_at, patient_id, branch_id, cashier_user_id, cashier_name, invoice_number, status FROM sales.sales
            WHERE organization_id = @o AND patient_id = ANY(@p) AND (@branches::uuid[] IS NULL OR branch_id = ANY(@branches)) AND (@at::timestamptz IS NULL OR (completed_at, id) < (@at, @before))
            ORDER BY completed_at DESC, id DESC LIMIT @limit
            """, r => new TimelineEvent(r.GetGuid(0), TimelineTypes.Sale, r.GetFieldValue<DateTimeOffset>(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetGuid(0)),
            ("o", request.OrganizationId), ("p", request.PatientIds.ToArray()), ("branches", request.BranchIds?.ToArray()), ("at", request.Before), ("before", request.BeforeId), ("limit", request.Limit));
    }
}
