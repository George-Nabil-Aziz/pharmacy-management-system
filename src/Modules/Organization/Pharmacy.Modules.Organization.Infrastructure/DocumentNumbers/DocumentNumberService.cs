using System.Globalization;
using Npgsql;

namespace Pharmacy.Modules.Organization.Infrastructure.DocumentNumbers;

/// <summary>
/// Assigns human-readable document numbers such as <c>CAI01-INV-2026-000123</c> (BR-G-24).
/// The counter row is locked by the caller's transaction: when the posting rolls back, the increment rolls back too,
/// so numbers never have gaps. Call this as the last statement before commit to keep the lock short.
/// </summary>
public static class DocumentNumberService
{
    private const string Sql = """
        INSERT INTO org.document_sequences (organization_id, branch_id, doc_type, year, last_value)
        VALUES (@organization, @branch, @type, @year, 1)
        ON CONFLICT (organization_id, branch_id, doc_type, year)
        DO UPDATE SET last_value = org.document_sequences.last_value + 1
        RETURNING last_value
        """;

    public static async Task<string> NextAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        Guid organizationId,
        Guid branchId,
        string branchCode,
        string documentType,
        int year,
        CancellationToken cancellationToken = default)
    {
        await using var command = new NpgsqlCommand(Sql, connection, transaction);
        command.Parameters.AddWithValue("organization", organizationId);
        command.Parameters.AddWithValue("branch", branchId);
        command.Parameters.AddWithValue("type", documentType);
        command.Parameters.AddWithValue("year", year);

        var value = (int)(await command.ExecuteScalarAsync(cancellationToken))!;
        return Format(branchCode, documentType, year, value);
    }

    public static string Format(string branchCode, string documentType, int year, int value)
        => string.Create(CultureInfo.InvariantCulture, $"{branchCode}-{documentType}-{year}-{value:D6}");
}
