using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <summary>Tells Organization that a branch has an open session. Opening one waits for a running change of the branch (foreign key), so none is missed.</summary>
public sealed class OpenCashSessionCheck : IOpenCashSessionCheck
{
    public Task<bool> HasOpenSessionAsync(DbTransaction transaction, Guid organizationId, Guid branchId, CancellationToken cancellationToken)
        => DbSession.Join(transaction, cancellationToken).ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM sales.cash_sessions WHERE organization_id = @o AND branch_id = @b AND status = 'Open')",
            ("o", organizationId), ("b", branchId));
}
