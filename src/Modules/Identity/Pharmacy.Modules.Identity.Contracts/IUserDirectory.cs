using System.Data.Common;

namespace Pharmacy.Modules.Identity.Contracts;

/// <param name="IsActive">False for invited and deactivated users.</param>
/// <param name="AllBranches">True when the user works in every branch; <paramref name="BranchIds"/> is then not relevant.</param>
public sealed record UserInfo(
    Guid Id, string FullName, bool IsActive, IReadOnlySet<string> Roles, IReadOnlySet<string> Permissions, bool AllBranches, IReadOnlySet<Guid> BranchIds)
{
    public bool HasBranch(Guid branchId) => AllBranches || BranchIds.Contains(branchId);
}

/// <summary>Read access to the organization's users for other modules.</summary>
public interface IUserDirectory
{
    /// <summary>Every user, including deactivated ones. Pass the transaction when the caller has one open.</summary>
    Task<IReadOnlyList<UserInfo>> ListAsync(Guid organizationId, DbTransaction? transaction, CancellationToken cancellationToken);
}
