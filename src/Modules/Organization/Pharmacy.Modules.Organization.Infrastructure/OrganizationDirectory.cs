using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Organization.Infrastructure;

public sealed class OrganizationDirectory(Db db) : IOrganizationDirectory
{
    public async Task<IReadOnlyList<Guid>> ListIdsAsync(CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.QueryAsync("SELECT id FROM org.organizations ORDER BY id", r => r.GetGuid(0));
    }

    public async Task<string?> GetNameAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await s.ScalarAsync<string>("SELECT name FROM org.organizations WHERE id = @o", ("o", organizationId));
    }

    public async Task<SellerProfile> GetSellerAsync(Guid organizationId, Guid branchId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return (await s.FirstAsync("""
            SELECT o.name, o.name_en, o.legal_name, o.tax_registration_number, o.commercial_registration_number, b.name AS branch_name, b.name_en AS branch_name_en,
                COALESCE(b.address_line, o.address_line) AS address_line, CASE WHEN b.address_line IS NULL THEN o.city ELSE b.city END AS city, COALESCE(b.phone, o.phone) AS phone
            FROM org.organizations o JOIN org.branches b ON b.organization_id = o.id WHERE o.id = @o AND b.id = @b
            """, r => new SellerProfile(r.GetString(0), r.Get<string>("name_en"), r.Get<string>("legal_name"), r.Get<string>("tax_registration_number"), r.Get<string>("commercial_registration_number"),
                r.GetString(5), r.Get<string>("branch_name_en"), r.Get<string>("address_line"), r.Get<string>("city"), r.Get<string>("phone")),
            ("o", organizationId), ("b", branchId)))!;
    }
}
