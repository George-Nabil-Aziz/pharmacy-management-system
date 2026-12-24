using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.Modules.Inventory.Infrastructure.Stock;

/// <summary>Adds the numbers of sales and receipts to movements. Documents of this module already have theirs.</summary>
public sealed class DocumentNumbers(IEnumerable<IStockDocumentNumbers> sources)
{
    public async Task<List<MovementView>> AddAsync(Guid organizationId, List<MovementView> movements, CancellationToken ct)
    {
        var missing = movements.Where(m => m.SourceDocumentNumber is null).Select(m => m.SourceDocumentId).ToHashSet();
        var numbers = new Dictionary<Guid, string>();
        foreach (var source in sources)
        {
            if (missing.Count == 0)
            {
                break;
            }

            foreach (var (id, number) in await source.FindAsync(organizationId, missing, ct))
            {
                numbers.Add(id, number);
                missing.Remove(id);
            }
        }

        return [.. movements.Select(m => numbers.TryGetValue(m.SourceDocumentId, out var number) ? m with { SourceDocumentNumber = number } : m)];
    }
}
