namespace Pharmacy.Modules.Organization.Contracts;

public sealed record BranchInfo(Guid Id, string Code, string Name, string TimeZone, bool IsActive);

/// <summary>Read access to the organization's branches for other modules.</summary>
public interface IBranchDirectory
{
    Task<IReadOnlyList<BranchInfo>> ListAsync(Guid organizationId, CancellationToken cancellationToken);
}
