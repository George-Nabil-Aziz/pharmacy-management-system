using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Prescriptions.Contracts;

namespace Pharmacy.Modules.Sales.Infrastructure.Returns;

/// <summary>The returns of dispensed lines, for the prescription they belong to (US-08-14-AC3).</summary>
public sealed class DispensedReturns : ISaleReturnNumbers
{
    public async Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> FindAsync(DbTransaction transaction, Guid organizationId, IReadOnlyCollection<Guid> saleLineIds, CancellationToken cancellationToken)
        => (await DbSession.Join(transaction, cancellationToken).QueryAsync("""
            SELECT DISTINCT n.sale_line_id, t.return_number FROM sales.sales_return_lines n JOIN sales.sales_returns t ON t.id = n.sales_return_id
            WHERE t.organization_id = @o AND n.sale_line_id = ANY(@ids) AND t.return_number IS NOT NULL ORDER BY t.return_number
            """, r => (Line: r.GetGuid(0), Number: r.GetString(1)), ("o", organizationId), ("ids", saleLineIds.ToArray())))
            .GroupBy(r => r.Line).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(r => r.Number)]);
}
