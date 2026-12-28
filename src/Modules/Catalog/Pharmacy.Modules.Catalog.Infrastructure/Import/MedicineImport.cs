using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure.Import;

/// <summary>
/// Previews and imports medicines from a file (US-03-14, US-03-15). It runs inside the request, in one transaction with its report and
/// its idempotency record: 20,000 rows need a small part of the time that NFR-03-005 allows, and an import that is interrupted leaves
/// nothing behind.
/// </summary>
internal sealed class MedicineImport(Db db, ISettingsReader settings, IMedicineStockProbe stock, TimeProvider clock)
{
    private const int MaxAttempts = 3;
    private static readonly Error PermissionDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission for this action.", ErrorKind.Forbidden);
    private static readonly Error Changing = new("COMMON.TRANSIENT_CONFLICT", "The data is busy. Please try again.", ErrorKind.Unavailable);

    public async Task<Result<ImportJob>> RunAsync(Actor actor, CsvUpload file, ImportOptions options, IdempotentRequest request, CancellationToken ct)
    {
        // An import does not open a way around the permissions of the form.
        if (!actor.Can("catalog.medicines.create") || !actor.Can("catalog.medicines.update") || (options.CreateMissingReferenceData && !actor.Can("catalog.reference-data.manage")))
        {
            return Result<ImportJob>.Failure(PermissionDenied);
        }

        var threshold = await settings.GetAsync(PharmacySettings.PriceChangeConfirmThresholdPercent, actor.OrganizationId, null, ct);
        for (var attempt = 1; ; attempt++)
        {
            var started = false;
            try
            {
                return await db.TransactOnceAsync(request, async s =>
                {
                    started = true;
                    return await s.ScalarAsync<bool>("SELECT pg_try_advisory_xact_lock(hashtextextended('catalog.import:' || @o::text, 0))", ("o", actor.OrganizationId))
                        ? Result<ImportJob>.Success(await RunAsync(s, actor, file, options, threshold))
                        : Result<ImportJob>.Failure(CatalogErrors.ImportInProgress);
                }, ct);
            }
            catch (PostgresException ex) when (!started && ex.SqlState == PostgresErrorCodes.LockNotAvailable)
            {
                return Result<ImportJob>.Failure(CatalogErrors.ImportInProgress); // the same request is still running
            }
            catch (Exception ex) when (ex is PlanOutdatedException or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation })
            {
                // Somebody saved the same code, barcode or name, or changed a medicine of the file. A new plan sees it and says so.
                if (attempt == MaxAttempts)
                {
                    return Result<ImportJob>.Failure(Changing);
                }
            }
        }
    }

    private async Task<ImportJob> RunAsync(DbSession s, Actor actor, CsvUpload file, ImportOptions options, int threshold)
    {
        var (id, startedAt, fileName) = (Guid.CreateVersion7(), Now(), FileName(file.FileName));
        var plan = await ImportPlan.MakeAsync(s, actor, file, options, threshold, stock);
        var errors = plan.Rows.Count - plan.Medicines.Count;
        var failed = !options.DryRun && options.Mode == ImportOptions.AllOrNothing && errors > 0;
        var writer = new ImportWriter(s, actor, plan, fileName);
        if (!options.DryRun && !failed)
        {
            await writer.SaveAsync();
        }

        int Count(string outcome) => plan.Medicines.Values.Count(m => m.Outcome == outcome);
        var finishedAt = Now();
        var job = new ImportJob(id, fileName, options.DryRun, options.MatchBy, options.Mode, failed ? "Failed" : errors > 0 ? "CompletedWithErrors" : "Completed", failed ? CatalogErrors.ImportHasErrors.Code : null,
            plan.Rows.Count, new ImportCounts(Count("Create"), Count("Update"), Count("Unchanged"), errors), plan.Medicines.Values.Count(m => m.UnitPriceStays), plan.References.New(plan.Medicines.Values.SelectMany(m => m.References)), startedAt, finishedAt, finishedAt + ImportReports.Kept);
        await ImportReports.SaveAsync(s, actor, job, plan, writer.Saved);
        if (!options.DryRun && !failed)
        {
            await s.AuditAsync(actor, "CATALOG.MEDICINES_IMPORTED", "ImportJob", id, after: new { job.FileName, job.MatchBy, job.Mode, job.TotalRows, job.Counts });
        }

        return job;
    }

    /// <summary>In microseconds, as the database stores it: the answer to a repeated request must be the same text.</summary>
    private DateTimeOffset Now() => new(clock.GetUtcNow().Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);

    /// <summary>The name for the report, the price history and the audit log; it comes from the computer of the user.</summary>
    private static string FileName(string name)
    {
        var clean = string.Concat(name.Split('/', '\\')[^1].Where(c => !char.IsControl(c) && !char.IsSurrogate(c))).Trim();
        return clean.Length == 0 ? "medicines.csv" : clean.Length > 120 ? clean[..120] : clean;
    }
}
