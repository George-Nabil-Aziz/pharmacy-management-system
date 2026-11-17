using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Organization.Domain;

/// <summary>A physical pharmacy site. The first release has exactly one (ADR-011, DEFERRED-SCOPE D-17).</summary>
public sealed class Branch : ITenantOwned
{
    private Branch()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public string Code { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public static Branch Create(Guid organizationId, string code, string name)
        => new() { Id = Guid.CreateVersion7(), OrganizationId = organizationId, Code = code, Name = name };
}
