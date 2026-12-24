using System.Data.Common;

namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>Human-readable document numbers such as <c>CAI01-INV-2026-000123</c> (BR-G-24).</summary>
public interface IDocumentNumbers
{
    /// <summary>
    /// The next number without gaps. The counter stays locked until the caller's transaction ends, so ask for it after
    /// every check has passed.
    /// </summary>
    Task<string> NextAsync(DbTransaction transaction, Guid organizationId, Guid branchId, string branchCode, string documentType, int year, CancellationToken cancellationToken);
}
