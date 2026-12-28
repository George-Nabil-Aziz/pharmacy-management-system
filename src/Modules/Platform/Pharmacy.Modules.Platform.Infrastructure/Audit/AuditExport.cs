using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <param name="Format"><c>csv</c> or <c>jsonl</c> (one JSON object in each line).</param>
/// <param name="Filter">As for the search; cursor and limit do not count.</param>
public sealed record AuditExportRequest(string? Format, AuditFilter? Filter);

/// <param name="MaxRows">VR-10-005.</param>
public sealed record AuditExportLimit(int MaxRows = 1_000_000);

/// <summary>The entries of an audit search as a file (US-10-05), made in the background by the shared exports.</summary>
public sealed class AuditExport(Db db, IUserDirectory users, AuditExportLimit limit) : IFileExportKind
{
    private const string Csv = "csv";
    private const string Jsonl = "jsonl";
    private const string Permission = "audit.logs.export";

    private static readonly Error TooLarge = new("AUDIT.EXPORT_TOO_LARGE", "More than one million entries match. Choose a shorter period.", ErrorKind.Unprocessable);

    // Arabic stays readable, and nothing here is put into a web page.
    private static readonly JsonSerializerOptions Lines = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    private static readonly string[] Header =
    [
        "occurredAtUtc", "eventCode", "category", "outcome", "actorType", "actorName", "actorUserId", "branchName", "branchId", "entityType", "entityId", "before", "after", "ipAddress", "userAgent", "correlationId",
        "id", "chainSequence", "previousHash", "hash",
    ];

    /// <summary>What a line of the JSON file has. With it an auditor can calculate the hashes again (SPEC-10 §8.5).</summary>
    private sealed record Entry(
        string OccurredAtUtc, string EventCode, string? Category, string Outcome, string ActorType, string? ActorName, Guid? ActorUserId, string? BranchName, Guid? BranchId, string EntityType, Guid EntityId,
        JsonElement? Before, JsonElement? After, string? IpAddress, string? UserAgent, string CorrelationId, Guid Id, long? ChainSequence, string? PreviousHash, string? Hash);

    /// <summary>What is stored with the export: also which branches the requester could see, because a file without a branch filter holds entries of all of them.</summary>
    private sealed record Stored(string Format, AuditFilter Filter, bool AllBranches, Guid[] Branches);

    private sealed record Row(SealedContent Content, long? Sequence, string? PreviousHash, string? Hash);

    public string Kind => "auditLog";

    public TimeSpan Lifetime => TimeSpan.FromHours(24);

    public Error? Check(Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(export);
        if (ExportAccess.Require(actor, export.BranchId, Permission) is { } denied)
        {
            return denied;
        }

        var stored = export.Read<Stored>();
        var stillInScope = export.BranchId is not null || actor.AllBranches || (!stored.AllBranches && stored.Branches.All(actor.HasBranch));
        return stillInScope ? null : AuditSearch.AccessDenied;
    }

    public async Task<Result<FileExportView>> RequestAsync(Actor actor, FileExports exports, AuditExportRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(exports);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Format is not (Csv or Jsonl))
        {
            return Result<FileExportView>.Failure(Errors.Validation(("format", "COMMON.VALUE_INVALID")));
        }

        var filter = (request.Filter ?? new AuditFilter(null, null, null, null, null, null, null, null, null, null, null, null, null)) with { Cursor = null, Limit = null };
        var query = AuditQuery.Of(actor, filter);
        if (!query.IsSuccess)
        {
            return Result<FileExportView>.Failure(query.Error!);
        }

        return await db.TransactAsync(async s =>
        {
            var rows = await s.ScalarAsync<long>($"SELECT count(*) FROM (SELECT 1 {AuditQuery.Rows} LIMIT @most) x", query.Value!.Parameters(actor, ("most", limit.MaxRows + 1)));
            return rows > limit.MaxRows
                ? Result<FileExportView>.Failure(TooLarge)
                : await exports.RequestAsync(s, actor, Kind, filter.BranchId, new Stored(request.Format, filter, actor.AllBranches, [.. actor.Branches.Select(b => b.Id)]));
        }, cancellationToken);
    }

    public async Task<Result<ExportedFile>> WriteAsync(Actor actor, FileExport export, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(export);
        var request = export.Read<Stored>();
        if (!request.AllBranches)
        {
            // Not more than at the request, when the user got more branches since: Check only knows those.
            actor = actor with { AllBranches = false, Branches = [.. actor.Branches.Where(b => request.Branches.Contains(b.Id))] };
        }

        var query = AuditQuery.Of(actor, request.Filter); // again, because a right may have ended
        if (!query.IsSuccess)
        {
            return Result<ExportedFile>.Failure(query.Error!);
        }

        var names = (await users.ListAsync(actor.OrganizationId, null, cancellationToken)).ToDictionary(u => u.Id, u => u.FullName);
        var branches = actor.Branches.ToDictionary(b => b.Id, b => b.Name);
        await using var s = await db.OpenAsync(cancellationToken);
        var rows = s.StreamAsync($"SELECT {AuditSealingJob.ContentColumns}, chain_sequence, previous_hash, hash {AuditQuery.Rows} ORDER BY occurred_at DESC, id DESC",
            r => new Row(AuditSealingJob.Read(r), r.Get<long?>("chain_sequence"), r.Get<string>("previous_hash"), r.Get<string>("hash")), query.Value!.Parameters(actor));
        var count = request.Format == Csv ? await WriteCsvAsync() : await WriteLinesAsync();
        var name = string.Create(CultureInfo.InvariantCulture, $"audit-log-{query.Value.From:yyyy-MM-dd}-{query.Value.To:yyyy-MM-dd}.{request.Format}");
        return Result<ExportedFile>.Success(new ExportedFile(name, request.Format == Csv ? "text/csv; charset=utf-8" : "application/x-ndjson; charset=utf-8", count));

        async Task<long> WriteCsvAsync()
        {
            var written = 0L;
            await using var csv = new CsvLines(output);
            await csv.WriteAsync(Header);
            await foreach (var row in rows)
            {
                var (c, known) = (row.Content, AuditEvents.All.GetValueOrDefault(row.Content.EventCode));
                await csv.WriteAsync(Time(c), c.EventCode, known?.Category, known?.Outcome ?? "Succeeded", c.ActorType, Name(names, c.ActorUserId), c.ActorUserId, Name(branches, c.BranchId), c.BranchId, c.EntityType, c.EntityId,
                    c.Before, c.After, c.IpAddress, c.UserAgent, c.CorrelationId, c.Id, row.Sequence, row.PreviousHash, row.Hash);
                written++;
            }

            return written;
        }

        async Task<long> WriteLinesAsync()
        {
            var written = 0L;
            await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 64 * 1024, leaveOpen: true) { NewLine = "\n" };
            await foreach (var row in rows)
            {
                var (c, known) = (row.Content, AuditEvents.All.GetValueOrDefault(row.Content.EventCode));
                await writer.WriteLineAsync(JsonSerializer.Serialize(new Entry(Time(c), c.EventCode, known?.Category, known?.Outcome ?? "Succeeded", c.ActorType, Name(names, c.ActorUserId), c.ActorUserId, Name(branches, c.BranchId), c.BranchId,
                    c.EntityType, c.EntityId, Json(c.Before), Json(c.After), c.IpAddress, c.UserAgent, c.CorrelationId, c.Id, row.Sequence, row.PreviousHash, row.Hash), Lines));
                written++;
            }

            return written;
        }
    }

    /// <summary>With the filter and the number of rows (US-10-05-AC2). The entry is not in its own file.</summary>
    public Task OnFinishedAsync(DbSession s, Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        var request = export.Read<Stored>();
        return s.AuditAsync(actor, "AUDIT.LOGS_EXPORTED", "FileExport", export.Id, after: new { request.Format, request.Filter, export.Status, export.RowCount, export.FailureCode }, branchId: export.BranchId);
    }

    private static string Time(SealedContent c) => c.OccurredAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture);

    private static string? Name(Dictionary<Guid, string> names, Guid? id) => id is { } known ? names.GetValueOrDefault(known) : null;

    private static JsonElement? Json(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
}
