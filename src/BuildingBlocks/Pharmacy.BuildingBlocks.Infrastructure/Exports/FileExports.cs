using System.Text.Json;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;

namespace Pharmacy.BuildingBlocks.Infrastructure.Exports;

/// <summary>Requests, state and download of background exports. <see cref="FileExportJob"/> makes the files.</summary>
public sealed class FileExports(Db db, IEnumerable<IFileExportKind> kinds, IFileStorage files, TimeProvider clock)
{
    /// <summary>FR-09-045: exports of one user that are not finished.</summary>
    public const int MaxOpen = 3;

    internal const string Columns = """
        SELECT id, organization_id, branch_id, requested_by, kind, parameters::text AS parameters, correlation_id, status, attempts, file_id, file_name, content_type, row_count, size_bytes, failure_code,
            requested_at, completed_at, expires_at FROM platform.file_exports
        """;

    private static readonly Error NotFound = new("COMMON.NOT_FOUND", "The export was not found.", ErrorKind.NotFound);
    private static readonly Error NotReady = new("EXPORTS.NOT_READY", "The file is not ready yet.", ErrorKind.Conflict);
    private static readonly Error HasFailed = new("EXPORTS.FAILED", "The file could not be made. Ask for it again.", ErrorKind.Conflict);
    private static readonly Error Expired = new("EXPORTS.EXPIRED", "The file was deleted. Ask for it again.", ErrorKind.Gone);
    private static readonly Error TooMany = new("EXPORTS.TOO_MANY", "Three of your files are still being made. Wait until one is ready.", ErrorKind.TooManyRequests);

    private readonly Dictionary<string, IFileExportKind> _kinds = kinds.ToDictionary(k => k.Kind, StringComparer.Ordinal);

    internal IFileExportKind KindOf(FileExport export) => _kinds[export.Kind];

    /// <summary>
    /// Queues a file in the caller's transaction. The caller checks the parameters before, and audits the request with the id. With
    /// <c>db.TransactOnceAsync</c> a repeated request gets the same export.
    /// </summary>
    /// <param name="branchId">Null when the file does not belong to one branch; the kind then decides what the user sees in it.</param>
    /// <param name="parameters">Everything the kind needs, stored as JSON.</param>
    public async Task<Result<FileExportView>> RequestAsync(DbSession s, Actor actor, string kind, Guid? branchId, object parameters)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(actor);
        var export = new FileExport(Guid.CreateVersion7(), actor.OrganizationId, branchId, actor.UserId, kind, JsonSerializer.Serialize(parameters, FileExport.Json), actor.CorrelationId, ExportStatus.Queued,
            null, null, null, null, null, clock.GetUtcNow(), null, null);
        if (KindOf(export).Check(actor, export) is { } denied)
        {
            return Result<FileExportView>.Failure(denied);
        }

        // One request of a user after the other, otherwise two at once could both be the third.
        await s.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@u, 0))", ("u", $"file-exports:{actor.UserId}"));
        if (await s.ScalarAsync<long>("SELECT count(*) FROM platform.file_exports WHERE organization_id = @o AND requested_by = @u AND status IN ('Queued', 'Running')", ("o", actor.OrganizationId), ("u", actor.UserId)) >= MaxOpen)
        {
            return Result<FileExportView>.Failure(TooMany);
        }

        await s.ExecuteAsync("""
            INSERT INTO platform.file_exports (id, organization_id, branch_id, requested_by, kind, parameters, correlation_id, requested_at) VALUES (@id, @o, @b, @u, @k, @p::jsonb, @c, @now)
            """, ("id", export.Id), ("o", export.OrganizationId), ("b", export.BranchId), ("u", export.RequestedBy), ("k", kind), ("p", export.Parameters), ("c", export.CorrelationId), ("now", export.RequestedAt));
        return Result<FileExportView>.Success(FileExportView.Of(export));
    }

    /// <summary>The newest 100 of the user, of the kinds the user may still have.</summary>
    public async Task<IReadOnlyList<FileExportView>> ListAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(cancellationToken);
        var own = await s.QueryAsync(Columns + " WHERE organization_id = @o AND requested_by = @u ORDER BY requested_at DESC, id DESC LIMIT 100", Map, ("o", actor.OrganizationId), ("u", actor.UserId));
        return [.. own.Where(e => KindOf(e).Check(actor, e) is null).Select(e => FileExportView.Of(Now(e)))];
    }

    public async Task<Result<FileExportView>> GetAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        var found = await FindAsync(actor, id, cancellationToken);
        return found.IsSuccess ? Result<FileExportView>.Success(FileExportView.Of(found.Value!)) : Result<FileExportView>.Failure(found.Error!);
    }

    /// <summary>The caller sends and disposes the content.</summary>
    public async Task<Result<(FileExport Export, Stream Content)>> OpenAsync(Actor actor, Guid id, CancellationToken cancellationToken)
    {
        var found = await FindAsync(actor, id, cancellationToken);
        var error = found.Error ?? found.Value!.Status switch
        {
            ExportStatus.Completed => null,
            ExportStatus.Expired => Expired,
            ExportStatus.Failed => HasFailed,
            _ => NotReady,
        };
        if (error is not null)
        {
            return Result<(FileExport, Stream)>.Failure(error);
        }

        var export = found.Value!;
        Stream content;
        try
        {
            content = await files.OpenReadAsync(export.FileId!.Value, cancellationToken);
        }
        catch (FileNotFoundException) // the job deleted it in this moment
        {
            return Result<(FileExport, Stream)>.Failure(Expired);
        }

        try
        {
            await db.TransactAsync(async s =>
            {
                await KindOf(export).OnDownloadAsync(s, actor, export);
                return Result.Success();
            }, cancellationToken);
            return Result<(FileExport, Stream)>.Success((export, content));
        }
        catch
        {
            await content.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Deletes finished files of a kind by the value of one parameter, whoever asked for them, for data that may no longer exist. The
    /// kind itself has to check in <see cref="IFileExportKind.OnFinishedAsync"/> that a file which is being made is still allowed.
    /// </summary>
    public async Task DeleteFilesAsync(DbSession s, Guid organizationId, string kind, string parameter, string value)
    {
        ArgumentNullException.ThrowIfNull(s);
        foreach (var export in await s.QueryAsync(Columns + " WHERE organization_id = @o AND kind = @k AND parameters ->> @n = @v AND status = 'Completed' ORDER BY id FOR UPDATE",
            Map, ("o", organizationId), ("k", kind), ("n", parameter), ("v", value)))
        {
            await files.DeleteAsync(export.FileId!.Value, s.Ct);
            await s.ExecuteAsync("UPDATE platform.file_exports SET status = 'Expired', file_id = NULL WHERE organization_id = @o AND id = @id", ("o", organizationId), ("id", export.Id));
        }
    }

    /// <summary>Of another user, also of the owner of the pharmacy: 404 (SPEC-09 §11).</summary>
    private async Task<Result<FileExport>> FindAsync(Actor actor, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        var export = await s.FirstAsync(Columns + " WHERE organization_id = @o AND requested_by = @u AND id = @id", Map, ("o", actor.OrganizationId), ("u", actor.UserId), ("id", id));
        return export is null ? Result<FileExport>.Failure(NotFound)
            : KindOf(export).Check(actor, export) is { } denied ? Result<FileExport>.Failure(denied)
            : Result<FileExport>.Success(Now(export));
    }

    /// <summary>A file expires at its time, not when the job gets to it.</summary>
    private FileExport Now(FileExport export) => export.Status == ExportStatus.Completed && export.ExpiresAt <= clock.GetUtcNow() ? export with { Status = ExportStatus.Expired } : export;

    internal static FileExport Map(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<Guid>("organization_id"), r.Get<Guid?>("branch_id"), r.Get<Guid>("requested_by"), r.Get<string>("kind")!, r.Get<string>("parameters")!,
        r.Get<string>("correlation_id")!, r.Get<string>("status")!, r.Get<string>("file_name"), r.Get<string>("content_type"), r.Get<long?>("row_count"), r.Get<long?>("size_bytes"), r.Get<string>("failure_code"),
        r.Get<DateTimeOffset>("requested_at"), r.Get<DateTimeOffset?>("completed_at"), r.Get<DateTimeOffset?>("expires_at")) { FileId = r.Get<Guid?>("file_id"), Attempts = r.Get<int>("attempts") };
}
