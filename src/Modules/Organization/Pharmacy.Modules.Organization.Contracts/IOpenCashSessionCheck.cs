using System.Data.Common;

namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>
/// Implemented by Sales, which comes after Organization: a branch cannot change its time zone while a cash session is
/// open (US-02-06-AC4). Until Sales registers it, no session can exist.
/// </summary>
public interface IOpenCashSessionCheck
{
    Task<bool> HasOpenSessionAsync(DbTransaction transaction, Guid organizationId, Guid branchId, CancellationToken cancellationToken);
}
