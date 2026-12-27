using Npgsql;
using NpgsqlTypes;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.BuildingBlocks.Infrastructure.Audit;

/// <summary>One sensitive operation to record (SPEC-10 sensitive-operation catalog).</summary>
/// <param name="ActorUserId">Null (or empty) when no user acted but the system itself, for example a job.</param>
public sealed record AuditEntry(
    Guid OrganizationId,
    Guid? BranchId,
    Guid? ActorUserId,
    string Action,
    string EntityType,
    Guid EntityId,
    string? BeforeJson,
    string? AfterJson,
    string CorrelationId);

/// <summary>
/// Writes an audit row on the caller's connection and transaction, so the audit entry commits or rolls back together
/// with the business change (BR-G-16). Address and browser of the request are added here (<see cref="RequestSource"/>). The table is append-only (BR-G-25).
/// </summary>
public static class AuditWriter
{
    private const string Sql = """
        INSERT INTO platform.audit_logs
            (id, organization_id, branch_id, actor_user_id, action, entity_type, entity_id, before_json, after_json, correlation_id, actor_type, ip_address, user_agent)
        VALUES
            (@id, @org, @branch, @actor, @action, @entityType, @entityId, @before, @after, @correlation, @actorType, @ip, @userAgent)
        """;

    public static async Task WriteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, AuditEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        await using var command = new NpgsqlCommand(Sql, connection, transaction);
        AddParameters(command.Parameters, entry);
        await ExecuteAsync(entry.Action, () => command.ExecuteNonQueryAsync(cancellationToken));
    }

    /// <summary>Like <see cref="WriteAsync"/> for many entries in few round trips.</summary>
    public static async Task WriteManyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, IEnumerable<AuditEntry> entries, CancellationToken cancellationToken = default)
    {
        foreach (var chunk in entries.Chunk(500))
        {
            await using var batch = new NpgsqlBatch(connection, transaction);
            foreach (var entry in chunk)
            {
                var command = new NpgsqlBatchCommand(Sql);
                AddParameters(command.Parameters, entry);
                batch.BatchCommands.Add(command);
            }

            await ExecuteAsync(chunk[0].Action, () => batch.ExecuteNonQueryAsync(cancellationToken));
        }
    }

    private static void AddParameters(NpgsqlParameterCollection parameters, AuditEntry entry)
    {
        var actor = entry.ActorUserId is { } id && id != Guid.Empty ? id : (Guid?)null;
        var source = RequestSource.Current;
        parameters.AddWithValue("id", Guid.CreateVersion7());
        parameters.AddWithValue("org", entry.OrganizationId);
        parameters.Add(new NpgsqlParameter("branch", NpgsqlDbType.Uuid) { Value = (object?)entry.BranchId ?? DBNull.Value });
        parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Uuid) { Value = (object?)actor ?? DBNull.Value });
        parameters.AddWithValue("actorType", actor is null ? "System" : "User");
        parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = (object?)source?.IpAddress ?? DBNull.Value });
        parameters.Add(new NpgsqlParameter("userAgent", NpgsqlDbType.Varchar) { Value = source?.UserAgent is { } agent ? agent[..Math.Min(agent.Length, 512)] : DBNull.Value });
        parameters.AddWithValue("action", entry.Action);
        parameters.AddWithValue("entityType", entry.EntityType);
        parameters.AddWithValue("entityId", entry.EntityId);
        parameters.Add(new NpgsqlParameter("before", NpgsqlDbType.Jsonb) { Value = (object?)entry.BeforeJson ?? DBNull.Value });
        parameters.Add(new NpgsqlParameter("after", NpgsqlDbType.Jsonb) { Value = (object?)entry.AfterJson ?? DBNull.Value });
        parameters.AddWithValue("correlation", entry.CorrelationId);
    }

    private static async Task ExecuteAsync(string action, Func<Task<int>> write)
    {
        try
        {
            await write();
        }
        catch (PostgresException ex) when (ex.SqlState is not (PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure
            or PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter))
        {
            throw new AuditWriteException(action, ex); // the others are temporary, or a wrong character in the request
        }
    }
}
