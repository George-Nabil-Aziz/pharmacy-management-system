using System.Data.Common;

namespace Pharmacy.Modules.Identity.Contracts;

/// <param name="IsActive">False for invited and deactivated users.</param>
/// <param name="AllBranches">True when the user works in every branch; <paramref name="BranchIds"/> is then not relevant.</param>
/// <param name="Roles">Codes of the system roles; custom roles have none.</param>
public sealed record UserInfo(
    Guid Id, string FullName, bool IsActive, IReadOnlySet<string> Roles, IReadOnlySet<string> Permissions, bool AllBranches, IReadOnlySet<Guid> BranchIds)
{
    /// <summary>The part of <see cref="Permissions"/> that comes from custom roles (US-01-09).</summary>
    public IReadOnlySet<string> CustomRolePermissions { get; init; } = new HashSet<string>();

    /// <summary>Custom roles have no code, so other modules name them by their id.</summary>
    public IReadOnlySet<Guid> CustomRoleIds { get; init; } = new HashSet<Guid>();

    public bool HasBranch(Guid branchId) => AllBranches || BranchIds.Contains(branchId);
}

/// <param name="SystemCode">Null for a custom role.</param>
public sealed record RoleInfo(Guid Id, string? SystemCode, string NameEn, string NameAr, IReadOnlySet<string> Permissions);

/// <summary>Read access to the organization's users for other modules.</summary>
public interface IUserDirectory
{
    /// <summary>Every user, including deactivated ones. Pass the transaction when the caller has one open.</summary>
    Task<IReadOnlyList<UserInfo>> ListAsync(Guid organizationId, DbTransaction? transaction, CancellationToken cancellationToken);

    /// <summary>The system roles first, then the custom ones by name.</summary>
    Task<IReadOnlyList<RoleInfo>> ListRolesAsync(Guid organizationId, DbTransaction? transaction, CancellationToken cancellationToken);
}
