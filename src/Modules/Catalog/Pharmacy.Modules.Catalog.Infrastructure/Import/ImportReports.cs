using System.Text;
using System.Text.Json;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure.Import;

public sealed record ImportCounts(int Create, int Update, int Unchanged, int Error);

/// <param name="Status"><c>Completed</c>, <c>CompletedWithErrors</c> or <c>Failed</c>; only a failed import has a <paramref name="FailureCode"/>.</param>
/// <param name="Counts">Of a preview or a failed import: what would have happened.</param>
/// <param name="UnitPriceStays">Rows with a new pack price whose price for one unit stays.</param>
/// <param name="NewReferenceData">Categories, manufacturers, ingredients and dosage forms that were missing.</param>
public sealed record ImportJob(Guid Id, string FileName, bool DryRun, string MatchBy, string Mode, string Status, string? FailureCode, int TotalRows, ImportCounts Counts, int UnitPriceStays,
    IReadOnlyList<NewReference> NewReferenceData, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, DateTimeOffset ExpiresAt);

public sealed record ImportRowResult(int Row, string Outcome, Guid? MedicineId, string? Code, string? Name, IReadOnlyList<RowProblem> Errors, IReadOnlyList<FieldChange> Changes);

/// <summary>The reports of previews and imports, kept for 30 days (US-03-15-AC1).</summary>
internal sealed class ImportReports(Db db, TimeProvider clock)
{
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);
    private static readonly string[] Outcomes = ["Create", "Update", "Unchanged", "Error"];
    private const string UnitPriceStays = "jsonb_path_exists(changes, '$[*] ? (@.unitPriceStays != null)')";
    private const string UnitPriceStaysCode = "CATALOG.IMPORT_UNIT_PRICE_STAYS";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<Result<ImportJob>> GetAsync(Actor actor, Guid id, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await FindAsync(s, actor, id) is { } job ? Result<ImportJob>.Success(job) : Result<ImportJob>.Failure(CatalogErrors.ImportJobNotFound);
    }

    public async Task<Result<Page<ImportRowResult>>> RowsAsync(Actor actor, Guid id, string? outcome, bool unitPriceStays, Paging paging, CancellationToken ct)
    {
        if (outcome is not null && !Outcomes.Contains(outcome))
        {
            return Result<Page<ImportRowResult>>.Failure(Errors.Validation(("outcome", "COMMON.INVALID_ENUM")));
        }

        await using var s = await db.OpenAsync(ct);
        if (await FindAsync(s, actor, id) is not { } job)
        {
            return Result<Page<ImportRowResult>>.Failure(CatalogErrors.ImportJobNotFound);
        }

        var total = unitPriceStays ? (outcome is null or "Update" ? job.UnitPriceStays : 0) : outcome switch { "Create" => job.Counts.Create, "Update" => job.Counts.Update, "Unchanged" => job.Counts.Unchanged, "Error" => job.Counts.Error, _ => job.TotalRows };
        return Result<Page<ImportRowResult>>.Success(new Page<ImportRowResult>(await ReadAsync(s, actor, id, outcome, unitPriceStays, paging.Size, paging.Offset), paging.Number, paging.Size, total));
    }

    /// <summary>The whole report as a CSV file: one line for each error or change.</summary>
    /// <param name="message">The text of an error code or note in the language of the user.</param>
    public async Task<Result<byte[]>> FileAsync(Actor actor, Guid id, Func<string, string> message, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        if (await FindAsync(s, actor, id) is null)
        {
            return Result<byte[]>.Failure(CatalogErrors.ImportJobNotFound);
        }

        var text = new StringBuilder("\uFEFF").Append(Csv.Line("row", "outcome", "code", "name", "column", "value", "newValue", "errorCode", "message"));
        foreach (var row in await ReadAsync(s, actor, id, null, false, ImportFile.MaxRows, 0))
        {
            foreach (var e in row.Errors)
            {
                text.Append(Csv.Line(row.Row, row.Outcome, row.Code, row.Name, e.Column, e.Value, null, e.Code, message(e.Code) + (e.OtherRow is { } other ? $" ({other})" : e.Medicine is { } medicine ? $" ({medicine})" : "")));
            }

            foreach (var c in row.Changes)
            {
                text.Append(Csv.Line(row.Row, row.Outcome, row.Code, row.Name, c.Column, c.From, c.To, null, c.UnitPriceStays is { } price ? $"{message(UnitPriceStaysCode)} ({price})" : null));
            }

            if (row.Errors.Count + row.Changes.Count == 0)
            {
                text.Append(Csv.Line(row.Row, row.Outcome, row.Code, row.Name, null, null, null, null, null));
            }
        }

        return Result<byte[]>.Success(Encoding.UTF8.GetBytes(text.ToString()));
    }

    /// <param name="saved">The medicines that were really saved.</param>
    public static async Task SaveAsync(DbSession s, Actor actor, ImportJob job, ImportPlan plan, IReadOnlyDictionary<ImportRow, (Guid Id, string Code)> saved)
    {
        await s.ExecuteAsync("""
            INSERT INTO catalog.import_jobs (id, organization_id, file_name, dry_run, match_by, mode, status, failure_code, total_rows, create_count, update_count, unchanged_count, error_count, new_reference_data,
                started_at, finished_at, expires_at, created_by)
            VALUES (@id, @o, @file, @dry, @match, @mode, @status, @failure, @total, @create, @update, @unchanged, @error, @new::jsonb, @started, @finished, @expires, @u)
            """, ("id", job.Id), ("o", actor.OrganizationId), ("file", job.FileName), ("dry", job.DryRun), ("match", job.MatchBy), ("mode", job.Mode), ("status", job.Status), ("failure", job.FailureCode),
            ("total", job.TotalRows), ("create", job.Counts.Create), ("update", job.Counts.Update), ("unchanged", job.Counts.Unchanged), ("error", job.Counts.Error), ("new", JsonSerializer.Serialize(job.NewReferenceData, Json)),
            ("started", job.StartedAt), ("finished", job.FinishedAt), ("expires", job.ExpiresAt), ("u", actor.UserId));
        var rows = plan.Rows.Select(row =>
        {
            var medicine = plan.Medicines.GetValueOrDefault(row);
            var current = medicine?.Current ?? plan.Matches.GetValueOrDefault(row);
            var isSaved = saved.TryGetValue(row, out var stored);
            return new ImportRowResult(row.Number, medicine?.Outcome ?? "Error", isSaved ? stored.Id : current?.Id, isSaved ? stored.Code : row.Code ?? current?.Code, medicine?.Input.TradeNameEn ?? row["tradeNameEn"] ?? current?.TradeNameEn,
                row.Problems, medicine?.Changes ?? []);
        }).ToList();
        await s.ExecuteAsync("""
            INSERT INTO catalog.import_rows (organization_id, job_id, row_number, outcome, medicine_id, code, name, errors, changes)
            SELECT @o, @job, r.* FROM (SELECT number, outcome, medicine, code, name, errors::jsonb, changes::jsonb
                FROM unnest(@numbers, @outcomes, @medicines, @codes, @names, @errors, @changes) AS u (number, outcome, medicine, code, name, errors, changes)) r
            """, ("o", actor.OrganizationId), ("job", job.Id), ("numbers", rows.Select(r => r.Row).ToArray()), ("outcomes", rows.Select(r => r.Outcome).ToArray()), ("medicines", rows.Select(r => r.MedicineId).ToArray()),
            ("codes", rows.Select(r => r.Code).ToArray()), ("names", rows.Select(r => r.Name).ToArray()), ("errors", rows.Select(r => JsonSerializer.Serialize(r.Errors, Json)).ToArray()),
            ("changes", rows.Select(r => JsonSerializer.Serialize(r.Changes, Json)).ToArray()));
    }

    private static Task<List<ImportRowResult>> ReadAsync(DbSession s, Actor actor, Guid id, string? outcome, bool unitPriceStays, int limit, int offset) => s.QueryAsync($"""
        SELECT * FROM catalog.import_rows WHERE organization_id = @o AND job_id = @id AND (@outcome::text IS NULL OR outcome = @outcome) AND (NOT @stays OR {UnitPriceStays}) ORDER BY row_number LIMIT @limit OFFSET @offset
        """, r => new ImportRowResult(r.Get<int>("row_number"), r.Get<string>("outcome")!, r.Get<Guid?>("medicine_id"), r.Get<string>("code"), r.Get<string>("name"),
            Read<RowProblem>(r, "errors"), Read<FieldChange>(r, "changes")), ("o", actor.OrganizationId), ("id", id), ("outcome", outcome), ("stays", unitPriceStays), ("limit", limit), ("offset", offset));

    private Task<ImportJob?> FindAsync(DbSession s, Actor actor, Guid id) => s.FirstAsync($"""
        SELECT *, (SELECT count(*)::int FROM catalog.import_rows WHERE organization_id = @o AND job_id = @id AND {UnitPriceStays}) AS unit_price_stays
        FROM catalog.import_jobs WHERE organization_id = @o AND id = @id AND expires_at > @now
        """,
        r => new ImportJob(r.Get<Guid>("id"), r.Get<string>("file_name")!, r.Get<bool>("dry_run"), r.Get<string>("match_by")!, r.Get<string>("mode")!, r.Get<string>("status")!, r.Get<string>("failure_code"), r.Get<int>("total_rows"),
            new ImportCounts(r.Get<int>("create_count"), r.Get<int>("update_count"), r.Get<int>("unchanged_count"), r.Get<int>("error_count")), r.Get<int>("unit_price_stays"), Read<NewReference>(r, "new_reference_data"),
            r.Get<DateTimeOffset>("started_at"), r.Get<DateTimeOffset>("finished_at"), r.Get<DateTimeOffset>("expires_at")),
        ("o", actor.OrganizationId), ("id", id), ("now", clock.GetUtcNow()));

    private static List<T> Read<T>(NpgsqlDataReader r, string column) => JsonSerializer.Deserialize<List<T>>(r.Get<string>(column)!, Json)!;
}

/// <summary>Deletes the reports that are older than 30 days.</summary>
internal sealed class ImportCleanupJob(Db db, TimeProvider clock) : IBackgroundJob
{
    public string Name => "catalog.import-cleanup";

    public TimeSpan Interval => TimeSpan.FromHours(24);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        await s.ExecuteAsync("DELETE FROM catalog.import_jobs WHERE expires_at <= @now", ("now", clock.GetUtcNow()));
    }
}
