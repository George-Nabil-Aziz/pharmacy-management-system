namespace Pharmacy.BuildingBlocks.Application;

/// <summary>The organization the current request or job works for.</summary>
public interface ITenantContext
{
    Guid OrganizationId { get; }
}

/// <summary>
/// Single-pharmacy context: the organization is fixed by configuration (ADR-011). When multi-organization support is
/// added, a token-based implementation replaces this one and callers do not change.
/// </summary>
public sealed class FixedTenantContext : ITenantContext
{
    public FixedTenantContext(Guid organizationId)
    {
        if (organizationId == Guid.Empty)
        {
            throw new ArgumentException("The organization id must not be empty.", nameof(organizationId));
        }

        OrganizationId = organizationId;
    }

    public Guid OrganizationId { get; }
}
