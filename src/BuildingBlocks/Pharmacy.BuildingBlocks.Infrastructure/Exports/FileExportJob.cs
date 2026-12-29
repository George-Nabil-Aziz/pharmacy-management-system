using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.BuildingBlocks.Infrastructure.Exports;

/// <summary>
/// Makes the requested files one after the other, tells their requesters, and deletes files that expired. Only one run works at a
/// time (a lock of the database that ends with the connection), so an export that is <c>Running</c> when a run begins was cut off
/// by a restart and is made again.
/// </summary>
public sealed partial class FileExportJob(Db db, FileExports exports, IFileStorage files, IActorLoader actors, IDomainEventPublisher events, TimeProvider clock, ILogger<FileExportJob> logger) : IBackgroundJob
{
    public const int MaxAttempts = 3;

    /// <summary>For one query of a file (NFR-09-005). Whoever needs more gets no file: the other jobs wait meanwhile.</summary>
    public static readonly TimeSpan MaxQueryTime = TimeSpan.FromMinutes(10);

    /// <summary>A run takes no further export after this time, because the other jobs wait for it.</summary>
    private static readonly TimeSpan MaxRun = TimeSpan.FromMinutes(1);

    public string Name => "platform.file-exports";

    public TimeSpan Interval => TimeSpan.Zero; // at every tick: somebody is waiting

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var alone = await DatabaseLock.TryAsync(db, Name, cancellationToken);
        if (alone is null)
        {
            return;
        }

        var started = Stopwatch.StartNew();
        var failures = new List<Exception>();
        foreach (var export in await OpenExportsAsync(cancellationToken))
        {
            if (started.Elapsed > MaxRun)
            {
                break;
            }

            try
            {
                if (await MakeAsync(export, cancellationToken) is { } failure)
                {
                    failures.Add(failure);
                }
            }
#pragma warning disable CA1031 // One export that cannot even be marked as failed must not keep all others waiting.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                failures.Add(ex);
            }
        }

        await DeleteExpiredAsync(cancellationToken);
        if (failures.Count > 0)
        {
            throw new AggregateException("Some exports could not be made.", failures); // recorded with the run of the job
        }
    }

    private async Task<List<FileExport>> OpenExportsAsync(CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync(FileExports.Columns + " WHERE status IN ('Queued', 'Running') ORDER BY requested_at, id", FileExports.Map);
    }

    /// <returns>The exception of a failure that nobody expected.</returns>
    private async Task<Exception?> MakeAsync(FileExport export, CancellationToken ct)
    {
        if (export.FileId is { } unfinished)
        {
            await files.DeleteAsync(unfinished, ct);
        }

        var actor = await actors.LoadAsync(export.RequestedBy, ct);
        if (actor is not null)
        {
            actor = actor with { CorrelationId = export.CorrelationId };
        }

        if (actor is null || exports.KindOf(export).Check(actor, export) is not null)
        {
            await FailAsync(export, actor, "EXPORTS.PERMISSION_REVOKED", ct);
            return null;
        }

        if (export.Attempts >= MaxAttempts) // the server stopped in the middle each time
        {
            await FailAsync(export, actor, "EXPORTS.GENERATION_FAILED", ct);
            return null;
        }

        var file = Guid.CreateVersion7();
        await using (var s = await db.OpenAsync(ct))
        {
            await s.ExecuteAsync("UPDATE platform.file_exports SET status = 'Running', attempts = attempts + 1, file_id = @f, started_at = @now WHERE organization_id = @o AND id = @id",
                ("f", file), ("now", clock.GetUtcNow()), ("o", export.OrganizationId), ("id", export.Id));
        }

        var working = Stopwatch.StartNew();
        try
        {
            Result<ExportedFile>? written = null;
            var size = await files.SaveAsync(file, async output =>
            {
                using var slowQueries = Db.AllowSlowQueries(MaxQueryTime);
                written = await exports.KindOf(export).WriteAsync(actor, export, output, ct);
            }, ct);
            if (!written!.IsSuccess)
            {
                await files.DeleteAsync(file, ct);
                await FailAsync(export, actor, written.Error!.Code, ct);
                return null;
            }

            await CompleteAsync(export, actor, written.Value!, size, ct);
            return null;
        }
#pragma warning disable CA1031 // Whatever happened, the export is tried again or ends as failed, and the next one gets its turn.
        catch (Exception ex) when (!ct.IsCancellationRequested)
#pragma warning restore CA1031
        {
            LogFailed(logger, ex, export.Id, export.Kind, export.Attempts + 1);
            await files.DeleteAsync(file, ct);
            if (export.Attempts + 1 >= MaxAttempts || working.Elapsed >= MaxQueryTime) // it would take as long again, and keep the other jobs waiting
            {
                await FailAsync(export, actor, "EXPORTS.GENERATION_FAILED", ct);
            }
            else
            {
                await using var s = await db.OpenAsync(ct);
                await s.ExecuteAsync("UPDATE platform.file_exports SET status = 'Queued', file_id = NULL WHERE organization_id = @o AND id = @id", ("o", export.OrganizationId), ("id", export.Id));
            }

            return ex;
        }
    }

    private Task<Result> CompleteAsync(FileExport export, Actor actor, ExportedFile file, long size, CancellationToken ct) => db.TransactAsync(async s =>
    {
        var now = clock.GetUtcNow();
        var kind = exports.KindOf(export);
        await s.ExecuteAsync("""
            UPDATE platform.file_exports SET status = 'Completed', file_name = @name, content_type = @type, row_count = @rows, size_bytes = @size, completed_at = @now, expires_at = @expires
            WHERE organization_id = @o AND id = @id
            """, ("name", file.FileName), ("type", file.ContentType), ("rows", file.RowCount), ("size", size), ("now", now), ("expires", now + kind.Lifetime), ("o", export.OrganizationId), ("id", export.Id));
        await kind.OnFinishedAsync(s, actor, export with
        {
            Status = ExportStatus.Completed, FileName = file.FileName, ContentType = file.ContentType, RowCount = file.RowCount, SizeBytes = size, CompletedAt = now, ExpiresAt = now + kind.Lifetime,
        });
        await NotifyAsync(s, export, NotificationType.ExportReady, new Dictionary<string, object?> { ["exportKind"] = export.Kind, ["fileName"] = file.FileName }, ct);
        return Result.Success();
    }, ct);

    /// <param name="actor">Null when the requester was deactivated.</param>
    private Task<Result> FailAsync(FileExport export, Actor? actor, string code, CancellationToken ct) => db.TransactAsync(async s =>
    {
        await s.ExecuteAsync("UPDATE platform.file_exports SET status = 'Failed', failure_code = @c, file_id = NULL, completed_at = @now WHERE organization_id = @o AND id = @id",
            ("c", code), ("now", clock.GetUtcNow()), ("o", export.OrganizationId), ("id", export.Id));
        if (actor is not null)
        {
            await exports.KindOf(export).OnFinishedAsync(s, actor, export with { Status = ExportStatus.Failed, FailureCode = code });
        }

        await NotifyAsync(s, export, NotificationType.ExportFailed, new Dictionary<string, object?> { ["exportKind"] = export.Kind }, ct);
        return Result.Success();
    }, ct);

    /// <summary>Without the branch: the requester gets it also when the branch was taken away.</summary>
    private Task NotifyAsync(DbSession s, FileExport export, string type, Dictionary<string, object?> parameters, CancellationToken ct)
        => events.PublishAsync(new NotificationRequested(s.Transaction!, export.OrganizationId, null, type, parameters, "FileExport", export.Id, RecipientUserId: export.RequestedBy, EventKey: export.Id.ToString()), ct);

    /// <summary>The file first: a row without its file is repaired by the next run, a file without a row would stay for ever. Rows are kept for 30 days, so that their users read what became of them.</summary>
    private async Task DeleteExpiredAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var s = await db.OpenAsync(ct);
        foreach (var export in await s.QueryAsync(FileExports.Columns + " WHERE status = 'Completed' AND expires_at <= @now", FileExports.Map, ("now", now)))
        {
            await files.DeleteAsync(export.FileId!.Value, ct);
            await s.ExecuteAsync("UPDATE platform.file_exports SET status = 'Expired', file_id = NULL WHERE organization_id = @o AND id = @id", ("o", export.OrganizationId), ("id", export.Id));
        }

        await s.ExecuteAsync("DELETE FROM platform.file_exports WHERE status IN ('Expired', 'Failed') AND requested_at < @old", ("old", now.AddDays(-30)));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Export {ExportId} of kind {ExportKind} failed at attempt {Attempt}")]
    private static partial void LogFailed(ILogger logger, Exception exception, Guid exportId, string exportKind, int attempt);
}
