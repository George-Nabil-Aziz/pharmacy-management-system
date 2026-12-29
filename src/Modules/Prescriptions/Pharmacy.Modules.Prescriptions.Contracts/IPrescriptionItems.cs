namespace Pharmacy.Modules.Prescriptions.Contracts;

public interface IPrescriptionItems
{
    /// <summary>The prescription of each item; unknown items are missing from the result.</summary>
    Task<IReadOnlyDictionary<Guid, Guid>> FindPrescriptionsAsync(Guid organizationId, IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken);
}
