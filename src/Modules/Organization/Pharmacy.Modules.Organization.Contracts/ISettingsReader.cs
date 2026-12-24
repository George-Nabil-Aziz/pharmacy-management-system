using System.Text.Json;

namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>Read access to the settings for other modules.</summary>
public interface ISettingsReader
{
    /// <summary>The effective value: branch, then organization, then the default. The key must exist in the settings registry.</summary>
    Task<JsonElement> GetAsync(Guid organizationId, Guid? branchId, string key, CancellationToken cancellationToken);
}
