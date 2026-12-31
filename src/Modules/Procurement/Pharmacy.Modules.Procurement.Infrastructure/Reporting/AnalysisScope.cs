using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Procurement.Infrastructure.Reporting;

/// <param name="BranchId">Without it all branches of the user together.</param>
/// <param name="From">First business date. Without it the period is the year that ends with <paramref name="To"/>.</param>
/// <param name="To">Last business date; today when it is missing.</param>
public sealed record AnalysisFilter(Guid? BranchId, DateOnly? From, DateOnly? To);

/// <summary>The branches and the period of an analysis of suppliers, after the checks.</summary>
internal sealed record AnalysisScope(Guid OrganizationId, IReadOnlyList<BranchInfo> Branches, DateOnly From, DateOnly To)
{
    private const int MaxDays = 366;

    private static readonly Error BranchNotFound = new("ORG.BRANCH_NOT_FOUND", "The branch was not found.", ErrorKind.NotFound);
    private static readonly Error BranchDenied = new("IDENTITY.BRANCH_ACCESS_DENIED", "You are not assigned to this branch.", ErrorKind.Forbidden);

    public static async Task<Result<AnalysisScope>> OfAsync(Actor actor, AnalysisFilter filter, IBranchDirectory branches, TimeProvider clock, CancellationToken ct)
    {
        if (filter.BranchId is { } asked && !actor.HasBranch(asked))
        {
            return Result<AnalysisScope>.Failure(actor.OrganizationBranchIds.Contains(asked) ? BranchDenied : BranchNotFound);
        }

        var own = (await branches.ListAsync(actor.OrganizationId, ct)).Where(b => filter.BranchId is { } one ? b.Id == one : actor.AllBranches || actor.HasBranch(b.Id)).ToList();
        var to = filter.To ?? new BusinessCalendar(clock).BusinessDateNow(own.FirstOrDefault()?.TimeZone ?? "Africa/Cairo");
        var from = filter.From ?? to.AddYears(-1).AddDays(1);
        return from > to || to.DayNumber - from.DayNumber >= MaxDays
            ? Result<AnalysisScope>.Failure(Errors.Validation(("from", "COMMON.OUT_OF_RANGE")))
            : Result<AnalysisScope>.Success(new AnalysisScope(actor.OrganizationId, own, from, to));
    }

    public (string, object?)[] Parameters => [("o", OrganizationId), ("branches", Branches.Select(b => b.Id).ToArray()), ("zones", Branches.Select(b => b.TimeZone).ToArray()), ("from", From), ("to", To)];
}
