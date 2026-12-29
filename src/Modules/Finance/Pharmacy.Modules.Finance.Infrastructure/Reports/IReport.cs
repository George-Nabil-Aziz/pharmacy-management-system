using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Finance.Domain;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>
/// Where a report is and who reads it. With it a report has a page, a file and a background file: <c>/branches/{branchId}/reports/{Path}</c>,
/// and <c>/reports/{Path}</c> when <see cref="OfOrganization"/>.
/// </summary>
/// <param name="Path">Below <c>/reports</c>; also the type of a background file.</param>
/// <param name="Permission">What a user needs to read it.</param>
public sealed record ReportInfo(string Path, string Permission)
{
    /// <summary>False for a report that compares branches and has no meaning for one.</summary>
    public bool OfBranch { get; init; } = true;

    /// <summary>True when it can also show several branches together, for holders of <c>reports.organization.read</c>.</summary>
    public bool OfOrganization { get; init; }

    /// <summary>
    /// True when the report adds up everything of the organization: then the user needs the scope of all branches, too (BR-02-015). False when
    /// it keeps to the branches of the user (BR-09-014).
    /// </summary>
    public bool NeedsAllBranches { get; init; } = true;

    /// <summary>More permissions than <see cref="Permission"/>, for several branches together.</summary>
    public IReadOnlyList<string> OrganizationPermissions { get; init; } = [];

    /// <param name="permission">Instead of the permission of the report.</param>
    public Error? Check(Actor actor, Guid? branchId, string? permission = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        string[] needed = branchId is null ? [ReportAccess.Organization, permission ?? Permission, .. OrganizationPermissions] : [permission ?? Permission];
        return !needed.All(actor.Can) ? ReportErrors.Denied
            : branchId is { } id ? actor.HasBranch(id) ? null : ReportErrors.BranchDenied
            : NeedsAllBranches && !actor.AllBranches ? ReportErrors.AllBranchesDenied
            : null;
    }
}

public static class ReportAccess
{
    public const string Organization = "reports.organization.read";
    public const string Export = "reports.export";
}

public interface IReport
{
    ReportInfo Info { get; }

    /// <summary>Checks the parameters and loads the rows, or only checks (<see cref="ReportMode.Check"/>).</summary>
    Task<Result<LoadedReport>> LoadAsync(ReportCall call, CancellationToken ct);
}

/// <summary>A report with its rows, ready to be shown or written.</summary>
/// <param name="Name">For the metadata, the audit log and the name of the file.</param>
/// <param name="Period">The dates it is about, after a preset was resolved.</param>
/// <param name="Page">The JSON answer.</param>
/// <param name="WriteCsv">All rows and the totals, line by line; <c>true</c> for Arabic headers.</param>
public sealed record LoadedReport(string Name, ReportPeriod Period, int RowCount, Func<object> Page, Func<Stream, bool, Task> WriteCsv);
