using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.BuildingBlocks.Web;

/// <summary>The branch a user works in, for records of organization-level endpoints (SPEC-07 §10, §11).</summary>
public static class BranchContext
{
    private static readonly Error NotFound = new("ORG.BRANCH_NOT_FOUND", "The branch was not found.", ErrorKind.NotFound);
    private static readonly Error Denied = new("IDENTITY.BRANCH_ACCESS_DENIED", "You do not have access to this branch.", ErrorKind.Forbidden);

    /// <summary>
    /// The branch of the <c>X-Branch-Id</c> header, checked against the user's branches. Without the header: the user's
    /// default branch, or null for a user of the whole organization.
    /// </summary>
    public static Result<Guid?> Resolve(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var actor = http.Actor();
        var header = http.Request.Headers["X-Branch-Id"].ToString();
        if (header.Length == 0)
        {
            return Result<Guid?>.Success(actor.AllBranches ? null : actor.Branches.FirstOrDefault(b => b.IsDefault)?.Id);
        }

        if (!Guid.TryParse(header, out var id) || !actor.OrganizationBranchIds.Contains(id))
        {
            return Result<Guid?>.Failure(NotFound);
        }

        return actor.HasBranch(id) ? Result<Guid?>.Success(id) : Result<Guid?>.Failure(Denied);
    }
}
