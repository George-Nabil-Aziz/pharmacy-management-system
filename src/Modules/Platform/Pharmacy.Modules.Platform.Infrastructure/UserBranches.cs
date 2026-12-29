using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Platform.Infrastructure;

internal static class UserBranches
{
    /// <summary>
    /// The branch whose hours count for something that belongs to a user and not to a branch, such as a sign-in or a digest: the only one of the
    /// user or of the pharmacy. Null for somebody with several; then the values of the organization count.
    /// </summary>
    public static Guid? OnlyBranch(this UserInfo user, IReadOnlyList<BranchInfo> all)
        => all.Count == 1 ? all[0].Id : !user.AllBranches && user.BranchIds.Count == 1 ? user.BranchIds.Single() : null;
}
