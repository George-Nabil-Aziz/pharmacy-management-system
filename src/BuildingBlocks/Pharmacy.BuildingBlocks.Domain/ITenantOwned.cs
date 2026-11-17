namespace Pharmacy.BuildingBlocks.Domain;

/// <summary>
/// Marks an entity that belongs to one organization. Every such entity gets the global query filter on
/// <see cref="OrganizationId"/>. The column exists even though the first release serves a single organization,
/// so multi-organization support can be added back without altering tables (ADR-011, DEFERRED-SCOPE D-01).
/// </summary>
public interface ITenantOwned
{
    Guid OrganizationId { get; }
}
