using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Contracts;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

/// <summary>Reference data that other modules ask for.</summary>
public sealed class ReferenceQueries(Db db) : IActiveIngredientQueries, ITaxCategoryCheck
{
    public async Task<IReadOnlyDictionary<Guid, ActiveIngredientName>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> ingredientIds, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        var rows = await s.QueryAsync("SELECT id, name_en, name_ar FROM catalog.active_ingredients WHERE organization_id = @o AND id = ANY (@ids)",
            r => (Id: r.GetGuid(0), Name: new ActiveIngredientName(r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2))), ("o", organizationId), ("ids", ingredientIds.ToArray()));
        return rows.ToDictionary(r => r.Id, r => r.Name);
    }

    public Task<bool> IsActiveAsync(DbTransaction transaction, Guid organizationId, Guid taxCategoryId, CancellationToken cancellationToken)
        => DbSession.Join(transaction, cancellationToken).ScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM catalog.tax_categories WHERE organization_id = @o AND id = @id AND is_active)", ("o", organizationId), ("id", taxCategoryId));
}
