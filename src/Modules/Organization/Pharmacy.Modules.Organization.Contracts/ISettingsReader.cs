namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>Read access to the settings registry (SPEC-10 §8.4) for other modules.</summary>
public interface ISettingsReader
{
    /// <summary>
    /// The effective value: branch, then organization, then the registry default. Throws for a key that is not in the
    /// registry, because that is a programming error.
    /// </summary>
    Task<T> ReadAsync<T>(Guid organizationId, Guid? branchId, string key, CancellationToken cancellationToken);
}
