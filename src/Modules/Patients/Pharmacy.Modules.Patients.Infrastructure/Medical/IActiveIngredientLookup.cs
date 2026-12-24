using System.Collections.Concurrent;

namespace Pharmacy.Modules.Patients.Infrastructure.Medical;

public sealed record ActiveIngredientName(string NameEn, string? NameAr);

/// <summary>What this module needs from the catalog's active ingredients.</summary>
public interface IActiveIngredientLookup
{
    /// <summary>
    /// Names of the ingredients that exist in the organization, deactivated ones included (an allergy to them stays
    /// valid). Unknown ids are left out of the result.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, ActiveIngredientName>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> ingredientIds, CancellationToken cancellationToken);
}

/// <summary>
/// TEMPORARY until Catalog.Contracts offers active ingredients: knows only what tests add, so every other ingredient id
/// is refused with <c>PATIENTS.INGREDIENT_NOT_FOUND</c>. Replace the registration in <see cref="PatientsModule"/> and delete this class.
/// </summary>
public sealed class TemporaryActiveIngredientLookup : IActiveIngredientLookup
{
    private readonly ConcurrentDictionary<(Guid Organization, Guid Ingredient), ActiveIngredientName> _known = new();

    public void Add(Guid organizationId, Guid ingredientId, ActiveIngredientName name) => _known[(organizationId, ingredientId)] = name;

    public Task<IReadOnlyDictionary<Guid, ActiveIngredientName>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> ingredientIds, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyDictionary<Guid, ActiveIngredientName>>(ingredientIds.Distinct().Where(id => _known.ContainsKey((organizationId, id))).ToDictionary(id => id, id => _known[(organizationId, id)]));
}
