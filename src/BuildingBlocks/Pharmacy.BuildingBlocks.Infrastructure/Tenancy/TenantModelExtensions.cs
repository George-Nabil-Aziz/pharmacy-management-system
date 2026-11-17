using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Infrastructure.Tenancy;

/// <summary>A DbContext that knows which organization it works for.</summary>
public interface ITenantScopedDbContext
{
    Guid CurrentOrganizationId { get; }
}

public static class TenantModelExtensions
{
    /// <summary>
    /// Adds <c>OrganizationId == context.CurrentOrganizationId</c> as a global query filter on every entity that
    /// implements <see cref="ITenantOwned"/>. The filter reads the property from the context instance, so it is
    /// evaluated per context even though EF caches the model.
    /// </summary>
    public static void ApplyTenantFilters<TContext>(this ModelBuilder modelBuilder, TContext context)
        where TContext : DbContext, ITenantScopedDbContext
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType)))
        {
            var entity = Expression.Parameter(entityType.ClrType, "e");
            var organization = Expression.Property(Expression.Convert(entity, typeof(ITenantOwned)), nameof(ITenantOwned.OrganizationId));
            var current = Expression.Property(Expression.Constant(context), nameof(ITenantScopedDbContext.CurrentOrganizationId));
            var filter = Expression.Lambda(Expression.Equal(organization, current), entity);
            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(filter);
        }
    }
}
