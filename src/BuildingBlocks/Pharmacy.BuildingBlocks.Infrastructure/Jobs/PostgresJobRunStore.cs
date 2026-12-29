using Npgsql;

namespace Pharmacy.BuildingBlocks.Infrastructure.Jobs;

public sealed class PostgresJobRunStore(string connectionString) : IJobRunStore
{
    public async Task<JobRunState?> FindAsync(string jobName, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT last_started_at, retry_requested_at FROM platform.job_runs WHERE name = @n", connection);
        command.Parameters.AddWithValue("n", jobName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? new JobRunState(reader.GetFieldValue<DateTimeOffset>(0), reader.IsDBNull(1) ? null : reader.GetFieldValue<DateTimeOffset>(1)) : null;
    }

    public async Task RecordAsync(string jobName, DateTimeOffset startedAt, DateTimeOffset finishedAt, bool succeeded, string? error, DateTimeOffset? retryRequestedAt, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            INSERT INTO platform.job_runs AS r (name, last_started_at, last_finished_at, last_status, last_error, consecutive_failures, failing_since)
            VALUES (@n, @started, @finished, @status, @error, @failed::int, CASE WHEN @failed THEN @started END)
            ON CONFLICT (name) DO UPDATE SET
                last_started_at = EXCLUDED.last_started_at, last_finished_at = EXCLUDED.last_finished_at,
                last_status = EXCLUDED.last_status, last_error = EXCLUDED.last_error,
                consecutive_failures = CASE WHEN @failed THEN r.consecutive_failures + 1 ELSE 0 END,
                failing_since = CASE WHEN @failed THEN COALESCE(r.failing_since, @started) END,
                retry_requested_at = CASE WHEN r.retry_requested_at = @retry THEN NULL ELSE r.retry_requested_at END; -- by its value and not by the clock, which may have been wrong
            INSERT INTO platform.job_failures (id, name, started_at, finished_at, error) SELECT @id, @n, @started, @finished, @error WHERE @failed;
            DELETE FROM platform.job_failures WHERE @failed AND name = @n AND started_at < @started - interval '30 days';
            """, connection);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("n", jobName);
        command.Parameters.AddWithValue("started", startedAt.UtcDateTime);
        command.Parameters.AddWithValue("finished", finishedAt.UtcDateTime);
        command.Parameters.AddWithValue("status", succeeded ? "Succeeded" : "Failed");
        command.Parameters.AddWithValue("failed", !succeeded);
        command.Parameters.Add(new NpgsqlParameter<DateTime?>("retry", NpgsqlTypes.NpgsqlDbType.TimestampTz) { TypedValue = retryRequestedAt?.UtcDateTime });
        command.Parameters.Add(new NpgsqlParameter<string?>("error", NpgsqlTypes.NpgsqlDbType.Text) { TypedValue = succeeded ? null : error ?? "" });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
