namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>
/// The printed numbers of the documents of a module that changes stock, for the stock card (US-04-08). Every such module
/// registers one. The number is asked for when the card is read, because a document gets it after its stock is posted.
/// </summary>
public interface IStockDocumentNumbers
{
    /// <summary>Ids that are not documents of this module are missing from the result.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindAsync(Guid organizationId, IReadOnlyCollection<Guid> documentIds, CancellationToken cancellationToken);
}
