using System.Data.Common;

namespace Pharmacy.Modules.Prescriptions.Contracts;

/// <summary>
/// The completed returns of dispensed sale lines, for the dispensing records of a prescription (FR-08-038). Sales implements it,
/// because this module may not call Sales.
/// </summary>
public interface ISaleReturnNumbers
{
    /// <summary>Lines without a return are missing from the result.</summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> FindAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> saleLineIds, CancellationToken cancellationToken);
}
