namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>How a payment is spread over the open invoices of a supplier unless the user decides otherwise (FR-05-046).</summary>
public static class OldestDueFirst
{
    /// <param name="amount">What there is to allocate.</param>
    /// <param name="outstanding">Of each invoice, the oldest due date first.</param>
    /// <returns>The amount for each invoice, in the same order; 0 when nothing is left for it.</returns>
    public static IReadOnlyList<decimal> Allocate(decimal amount, IEnumerable<decimal> outstanding)
    {
        ArgumentNullException.ThrowIfNull(outstanding);
        var left = Math.Max(amount, 0);
        var allocated = new List<decimal>();
        foreach (var open in outstanding)
        {
            var part = Math.Min(left, open);
            allocated.Add(part);
            left -= part;
        }

        return allocated;
    }
}
