using Microsoft.EntityFrameworkCore;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Tenancy;
using Pharmacy.Modules.Organization.Domain;

namespace Pharmacy.Modules.Organization.Infrastructure;

public sealed class OrganizationDbContext(DbContextOptions<OrganizationDbContext> options, ITenantContext tenant)
    : DbContext(options), ITenantScopedDbContext
{
    public DbSet<Branch> Branches => Set<Branch>();

    public Guid CurrentOrganizationId => tenant.OrganizationId;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema("org");
        modelBuilder.Entity<Branch>(b =>
        {
            b.ToTable("branches");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).HasColumnName("id");
            b.Property(x => x.OrganizationId).HasColumnName("organization_id");
            b.Property(x => x.Code).HasColumnName("code").HasMaxLength(10);
            b.Property(x => x.Name).HasColumnName("name").HasMaxLength(200);
        });
        modelBuilder.ApplyTenantFilters(this);
    }
}
