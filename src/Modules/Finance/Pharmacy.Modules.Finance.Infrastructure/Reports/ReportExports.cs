using System.Globalization;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <param name="ReportType">The path of the report below <c>/reports</c>, for example <c>sales/daily</c>.</param>
/// <param name="BranchId">Null for all branches of the user together.</param>
/// <param name="Parameters">The parameters of its address. One that is null counts as missing.</param>
/// <param name="Format"><c>csv</c>.</param>
public sealed record ReportExportRequest(string? ReportType, Guid? BranchId, Dictionary<string, string?>? Parameters, string? Format);

/// <summary>What is stored with the export: also which branches the requester could see, because a file without a branch holds the figures of all of them.</summary>
internal sealed record StoredReport(string ReportType, Dictionary<string, string> Parameters, bool AllBranches, Guid[] Branches);

/// <summary>Files of reports that are too large to be made while the user waits (US-09-19).</summary>
public sealed class ReportExports(Db db, FileExports exports, IEnumerable<IReport> reports)
{
    public async Task<Result<FileExportView>> RequestAsync(Actor actor, ReportExportRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var report = reports.FirstOrDefault(r => r.Info.Path == request.ReportType && (request.BranchId is null ? r.Info.OfOrganization : r.Info.OfBranch));
        if (report is null || request.Format != "csv")
        {
            return Result<FileExportView>.Failure(Errors.Validation(report is null ? ("reportType", "REPORTS.UNKNOWN_REPORT_TYPE") : ("format", ReportErrors.UnsupportedFormat)));
        }

        if (request.BranchId is { } branch && !actor.OrganizationBranchIds.Contains(branch))
        {
            return Result<FileExportView>.Failure(new Error("ORG.BRANCH_NOT_FOUND", "The branch was not found.", ErrorKind.NotFound));
        }

        if (report.Info.Check(actor, request.BranchId) is { } denied)
        {
            return Result<FileExportView>.Failure(denied);
        }

        var parameters = (request.Parameters ?? []).Where(p => p.Value is not null && p.Key is not ("format" or "page" or "pageSize")).ToDictionary(p => p.Key, p => p.Value!);
        var check = await report.LoadAsync(new ReportCall(actor, request.BranchId, parameters, ReportMode.Check), ct);
        if (!check.IsSuccess)
        {
            return Result<FileExportView>.Failure(check.Error!);
        }

        // "Today" is the day of the request, also when the file is made after midnight.
        if (parameters.Remove("preset"))
        {
            (parameters["from"], parameters["to"]) = (check.Value!.Period.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), check.Value.Period.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        return await db.TransactAsync(async s =>
        {
            var stored = new StoredReport(report.Info.Path, parameters, actor.AllBranches, [.. actor.Branches.Select(b => b.Id)]);
            var export = await exports.RequestAsync(s, actor, ReportFile.KindName, request.BranchId, stored);
            if (export.IsSuccess)
            {
                await ReportFile.AuditAsync(s, actor, export.Value!.Id, request.BranchId, stored, null, export.Value.Status);
            }

            return export;
        }, ct);
    }
}

/// <summary>Makes the CSV file of a report with exactly the rows and totals of the report itself (BR-09-015).</summary>
public sealed class ReportFile(IEnumerable<IReport> reports) : IFileExportKind
{
    internal const string KindName = "report";

    public string Kind => "report";

    public TimeSpan Lifetime => TimeSpan.FromHours(24); // FR-09-044

    /// <summary>A report that a later version no longer has is refused, too.</summary>
    public Error? Check(Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!actor.Can(ReportAccess.Export) || Find(export) is not { } report)
        {
            return ReportErrors.Denied;
        }

        var stored = export.Read<StoredReport>();
        var stillInScope = export.BranchId is not null || actor.AllBranches || (!stored.AllBranches && stored.Branches.All(actor.HasBranch));
        return report.Info.Check(actor, export.BranchId) ?? (stillInScope ? null : ReportErrors.BranchDenied);
    }

    public async Task<Result<ExportedFile>> WriteAsync(Actor actor, FileExport export, Stream output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(export);
        var stored = export.Read<StoredReport>();
        var parameters = stored.Parameters;
        if (export.BranchId is null && !stored.AllBranches)
        {
            // Not more than at the request, when the user got more branches since: Check only knows those.
            actor = actor with { AllBranches = false, Branches = [.. actor.Branches.Where(b => stored.Branches.Contains(b.Id))] };
        }

        var loaded = await Find(export)!.LoadAsync(new ReportCall(actor, export.BranchId, parameters, ReportMode.Background), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return Result<ExportedFile>.Failure(loaded.Error!);
        }

        await loaded.Value!.WriteCsv(output, parameters.GetValueOrDefault("lang") == "ar");
        return Result<ExportedFile>.Success(new ExportedFile(ReportEndpoints.FileName(loaded.Value), ReportEndpoints.CsvType, loaded.Value.RowCount));
    }

    public Task OnFinishedAsync(DbSession s, Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        return AuditAsync(s, actor, export.Id, export.BranchId, export.Read<StoredReport>(), export.RowCount, export.FailureCode ?? export.Status);
    }

    public Task OnDownloadAsync(DbSession s, Actor actor, FileExport export)
    {
        ArgumentNullException.ThrowIfNull(export);
        return AuditAsync(s, actor, export.Id, export.BranchId, export.Read<StoredReport>(), export.RowCount, "Downloaded");
    }

    internal static Task AuditAsync(DbSession s, Actor actor, Guid id, Guid? branchId, StoredReport stored, long? rowCount, string outcome)
        => s.AuditAsync(actor, "FINANCE.REPORT_EXPORTED", "FileExport", id, after: new { report = stored.ReportType, stored.Parameters, format = "csv", rowCount, outcome }, branchId: branchId);

    private IReport? Find(FileExport export) => export.Read<StoredReport>() is var stored ? reports.FirstOrDefault(r => r.Info.Path == stored.ReportType) : null;
}
