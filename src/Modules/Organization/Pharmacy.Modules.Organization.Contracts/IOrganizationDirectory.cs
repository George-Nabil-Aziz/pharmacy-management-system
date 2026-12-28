namespace Pharmacy.Modules.Organization.Contracts;

/// <summary>The pharmacy and one branch as printed on invoices. Documents store a copy, because the profile can change later.</summary>
/// <param name="Phone">Phone and address of the branch, or of the organization when the branch has none.</param>
public sealed record SellerProfile(
    string NameAr, string? NameEn, string? LegalName, string? TaxRegistrationNumber, string? CommercialRegistrationNumber,
    string BranchNameAr, string? BranchNameEn, string? AddressLine, string? City, string? Phone);

/// <summary>Read access to the organization itself for other modules.</summary>
public interface IOrganizationDirectory
{
    /// <summary>All of them, for background jobs.</summary>
    Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken cancellationToken);

    Task<string?> GetNameAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Uses its own connection, so call it before opening a transaction.</summary>
    Task<SellerProfile> GetSellerAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken);
}
