using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Catalog.Infrastructure;

/// <summary>The branch check for a branch given as a query value; branches in the route are checked by the middleware.</summary>
internal static class BranchScope
{
    public static Error? Check(Actor actor, Guid branchId)
        => !actor.OrganizationBranchIds.Contains(branchId) ? new Error("ORG.BRANCH_NOT_FOUND", "The branch was not found.", ErrorKind.NotFound)
            : actor.HasBranch(branchId) ? null
            : new Error("IDENTITY.BRANCH_ACCESS_DENIED", "You do not have access to this branch.", ErrorKind.Forbidden);
}
