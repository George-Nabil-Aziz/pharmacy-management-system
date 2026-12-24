namespace Pharmacy.Modules.Catalog.Contracts;

public sealed record ActiveIngredientName(string NameEn, string? NameAr);

/// <summary>Active ingredients for other modules (allergies refer to them).</summary>
public interface IActiveIngredientQueries
{
    /// <summary>
    /// Names of the ingredients that exist in the organization, deactivated ones included (an allergy to them stays
    /// valid). Unknown ids are left out of the result.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ActiveIngredientName>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> ingredientIds, CancellationToken cancellationToken);
}
