using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.BuildingBlocks.Infrastructure.ActionLog;

/// <summary>
/// Writes the buffered entries every two seconds (FR-10-015 allows five at risk), and what is left when the application stops. While the
/// database does not answer, the batch is kept and tried again.
/// </summary>
/// <param name="services">Asked for the database only when there is something to write: without entries this works without one.</param>
public sealed partial class ActionLogWriter(ActionLogBuffer buffer, IServiceProvider services, ILogger<ActionLogWriter> logger) : BackgroundService
{
    private const int BatchSize = 1000;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private List<ActionLogEntry> _batch = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await FlushAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The application stops; StopAsync writes the rest.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await FlushAsync(cancellationToken);
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (_batch.Count > 0 || !buffer.IsEmpty)
            {
                if (_batch.Count == 0)
                {
                    _batch = buffer.Take(BatchSize);
                }

                await WriteAsync(services.GetRequiredService<Db>(), _batch, cancellationToken);
                _batch = [];
            }
        }
        catch (PostgresException ex) when (!ex.IsTransient)
        {
            LogLost(logger, ex, _batch.Count); // the same batch would fail again and hold up all later ones
            _batch = [];
        }
#pragma warning disable CA1031 // Nothing that happens here may stop the API.
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogDelayed(logger, ex);
        }

        if (buffer.TakeDropped() is > 0 and var dropped)
        {
            LogDropped(logger, dropped);
        }
    }

    private static async Task WriteAsync(Db db, List<ActionLogEntry> entries, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        try
        {
            await CopyAsync(s.Connection, entries, cancellationToken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.CheckViolation)
        {
            // No partition for this month: the daily job that creates them did not run for weeks.
            foreach (var moment in entries.Select(e => e.OccurredAt.UtcDateTime).DistinctBy(t => (t.Year, t.Month)))
            {
                await s.ExecuteAsync("SELECT platform.ensure_action_log_month(@t)", ("t", moment));
            }

            await CopyAsync(s.Connection, entries, cancellationToken);
        }
    }

    private static async Task CopyAsync(NpgsqlConnection connection, List<ActionLogEntry> entries, CancellationToken cancellationToken)
    {
        await using var writer = await connection.BeginBinaryImportAsync("""
            COPY platform.api_action_logs (id, occurred_at, organization_id, branch_id, user_id, method, route_template, status_code, duration_ms, correlation_id, ip_address, user_agent) FROM STDIN (FORMAT BINARY)
            """, cancellationToken);
        foreach (var e in entries)
        {
            await writer.StartRowAsync(cancellationToken);
            await writer.WriteAsync(e.Id, NpgsqlDbType.Uuid, cancellationToken);
            await writer.WriteAsync(e.OccurredAt.UtcDateTime, NpgsqlDbType.TimestampTz, cancellationToken);
            await writer.WriteAsync(e.OrganizationId, NpgsqlDbType.Uuid, cancellationToken);
            await WriteOrNullAsync(writer, e.BranchId, NpgsqlDbType.Uuid, cancellationToken);
            await writer.WriteAsync(e.UserId, NpgsqlDbType.Uuid, cancellationToken);
            await writer.WriteAsync(e.Method, NpgsqlDbType.Varchar, cancellationToken);
            await writer.WriteAsync(e.RouteTemplate, NpgsqlDbType.Varchar, cancellationToken);
            await writer.WriteAsync((short)e.StatusCode, NpgsqlDbType.Smallint, cancellationToken);
            await writer.WriteAsync(e.DurationMs, NpgsqlDbType.Integer, cancellationToken);
            await writer.WriteAsync(e.CorrelationId, NpgsqlDbType.Varchar, cancellationToken);
            await WriteOrNullAsync(writer, e.IpAddress, NpgsqlDbType.Inet, cancellationToken);
            await WriteOrNullAsync(writer, e.UserAgent, NpgsqlDbType.Varchar, cancellationToken);
        }

        await writer.CompleteAsync(cancellationToken);
    }

    private static Task WriteOrNullAsync<T>(NpgsqlBinaryImporter writer, T? value, NpgsqlDbType type, CancellationToken cancellationToken)
        => value is null ? writer.WriteNullAsync(cancellationToken) : writer.WriteAsync(value, type, cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The action log could not be written; trying again")]
    private static partial void LogDelayed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Count} entries of the action log were refused by the database and are lost")]
    private static partial void LogLost(ILogger logger, Exception exception, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} entries of the action log were lost because the database did not keep up")]
    private static partial void LogDropped(ILogger logger, long count);
}
