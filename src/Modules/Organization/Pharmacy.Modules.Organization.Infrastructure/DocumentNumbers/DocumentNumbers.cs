using System.Data.Common;
using Npgsql;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Organization.Infrastructure.DocumentNumbers;

public sealed class DocumentNumbers : IDocumentNumbers
{
    public Task<string> NextAsync(DbTransaction transaction, Guid organizationId, Guid branchId, string branchCode, string documentType, DateOnly businessDate, CancellationToken cancellationToken)
    {
        var npgsql = (NpgsqlTransaction)transaction;
        return DocumentNumberService.NextAsync(npgsql.Connection!, npgsql, organizationId, branchId, branchCode, documentType, businessDate.Year, cancellationToken);
    }
}
