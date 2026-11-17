using Npgsql;

namespace Pharmacy.BuildingBlocks.Infrastructure.Jobs;

public sealed class PostgresJobRunStore(string connectionString) : IJobRunStore
{
    public async Task<DateTimeOffset?> LastStartedAsync(string jobName, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT last_started_at FROM platform.job_runs WHERE name = @n", connection);
        command.Parameters.AddWithValue("n", jobName);
        return await command.ExecuteScalarAsync(cancellationToken) is DateTime started
            ? new DateTimeOffset(DateTime.SpecifyKind(started, DateTimeKind.Utc))
            : null;
    }

    public async Task RecordAsync(string jobName, DateTimeOffset startedAt, DateTimeOffset finishedAt, bool succeeded, string? error, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            INSERT INTO platform.job_runs (name, last_started_at, last_finished_at, last_status, last_error)
            VALUES (@n, @started, @finished, @status, @error)
            ON CONFLICT (name) DO UPDATE SET
                last_started_at = EXCLUDED.last_started_at, last_finished_at = EXCLUDED.last_finished_at,
                last_status = EXCLUDED.last_status, last_error = EXCLUDED.last_error
            """, connection);
        command.Parameters.AddWithValue("n", jobName);
        command.Parameters.AddWithValue("started", startedAt.UtcDateTime);
        command.Parameters.AddWithValue("finished", finishedAt.UtcDateTime);
        command.Parameters.AddWithValue("status", succeeded ? "Succeeded" : "Failed");
        command.Parameters.AddWithValue("error", (object?)error ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
