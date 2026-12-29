namespace Pharmacy.Modules.Catalog.Contracts;

public interface IMedicineAlternatives
{
    /// <summary>
    /// The active medicines that are linked as alternatives, by name; null when the medicine does not exist. Show them as
    /// information only: somebody has to decide whether one is suitable (BR-03-017).
    /// </summary>
    Task<IReadOnlyList<Guid>?> FindActiveAsync(Guid organizationId, Guid medicineId, CancellationToken cancellationToken);
}
