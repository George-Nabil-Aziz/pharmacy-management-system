namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>Read access to the organization itself for other modules.</summary>
public interface IOrganizationDirectory
{
    Task<string?> GetNameAsync(Guid organizationId, CancellationToken cancellationToken);
}
