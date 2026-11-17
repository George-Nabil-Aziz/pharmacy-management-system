using Npgsql;
using NpgsqlTypes;

namespace Pharmacy.BuildingBlocks.Infrastructure.Audit;

/// <summary>One sensitive operation to record (SPEC-10 sensitive-operation catalog).</summary>
public sealed record AuditEntry(
    Guid OrganizationId,
    Guid? BranchId,
    Guid ActorUserId,
    string Action,
    string EntityType,
    Guid EntityId,
    string? BeforeJson,
    string? AfterJson,
    string CorrelationId);

/// <summary>
/// Writes an audit row on the caller's connection and transaction, so the audit entry commits or rolls back together
/// with the business change (BR-G-16). The table is append-only (BR-G-25).
/// </summary>
public static class AuditWriter
{
    private const string Sql = """
        INSERT INTO platform.audit_logs
            (id, organization_id, branch_id, actor_user_id, action, entity_type, entity_id, before_json, after_json, correlation_id)
        VALUES
            (@id, @org, @branch, @actor, @action, @entityType, @entityId, @before, @after, @correlation)
        """;

    public static async Task WriteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var command = new NpgsqlCommand(Sql, connection, transaction);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("org", entry.OrganizationId);
        command.Parameters.Add(new NpgsqlParameter("branch", NpgsqlDbType.Uuid) { Value = (object?)entry.BranchId ?? DBNull.Value });
        command.Parameters.AddWithValue("actor", entry.ActorUserId);
        command.Parameters.AddWithValue("action", entry.Action);
        command.Parameters.AddWithValue("entityType", entry.EntityType);
        command.Parameters.AddWithValue("entityId", entry.EntityId);
        command.Parameters.Add(new NpgsqlParameter("before", NpgsqlDbType.Jsonb) { Value = (object?)entry.BeforeJson ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Jsonb) { Value = (object?)entry.AfterJson ?? DBNull.Value });
        command.Parameters.AddWithValue("correlation", entry.CorrelationId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
