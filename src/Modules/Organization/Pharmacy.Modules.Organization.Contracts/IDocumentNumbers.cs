using System.Data.Common;

namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>Numbers of business documents, without gaps, such as <c>CAI01-INV-2026-000123</c> (BR-G-24).</summary>
public interface IDocumentNumbers
{
    /// <summary>
    /// The next number, in the caller's transaction: when it rolls back the number is free again. The counter stays locked
    /// until the transaction ends, so call this after every other lock of the operation (BR-04-007).
    /// </summary>
    /// <param name="documentType">For example <c>INV</c>, <c>GRN</c> or <c>ADJ</c>.</param>
    /// <param name="businessDate">Its year is part of the number.</param>
    Task<string> NextAsync(DbTransaction transaction, Guid organizationId, Guid branchId, string branchCode, string documentType, DateOnly businessDate, CancellationToken cancellationToken);
}
