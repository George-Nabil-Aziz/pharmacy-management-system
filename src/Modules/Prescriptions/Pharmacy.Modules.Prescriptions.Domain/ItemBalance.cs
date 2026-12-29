namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>A decision to give <paramref name="Quantity"/> units of another medicine for <paramref name="ItemQuantity"/> units of the item (US-08-16).</summary>
/// <param name="Dispensed">Units of the substitute that were given.</param>
public sealed record SubstitutionBalance(Guid Id, Guid MedicineId, int ItemQuantity, int Quantity, int Dispensed, bool IsActive)
{
    /// <summary>What it counts on the item, as the database calculates it: rounded down while it is active, rounded up afterwards.</summary>
    public int Counted => IsActive ? (int)((long)Dispensed * ItemQuantity / Quantity) : Used;

    /// <summary>Every unit of the item that it touched. This much can never be given as something else.</summary>
    public int Used => (int)((((long)Dispensed * ItemQuantity) + Quantity - 1) / Quantity);
}

/// <summary>
/// What can still be dispensed of an item in its present fill, as the prescribed medicine or as its substitute. Together they never
/// reach more than was prescribed (BR-08-009), also when a substitute was given in part and its rest is not a whole unit of the item.
/// All quantities are whole base units.
/// </summary>
/// <param name="Directly">Dispensed of the prescribed medicine, without the excess of whole packs.</param>
/// <param name="Substitutions">All of this fill; at most one is active.</param>
public sealed record ItemBalance(int Prescribed, int Directly, IReadOnlyList<SubstitutionBalance> Substitutions)
{
    public SubstitutionBalance? Active => Substitutions.FirstOrDefault(s => s.IsActive);

    /// <summary>What the prescription shows as remaining.</summary>
    public int Remaining => Math.Max(0, Prescribed - Directly - Substitutions.Sum(s => s.Counted));

    /// <summary>What can be given of the prescribed medicine, or covered by a new substitution.</summary>
    public int Free => Math.Max(0, Prescribed - Directly - Substitutions.Sum(s => s.Used));

    /// <summary>Units of the active substitute that can be given; 0 without one.</summary>
    public int SubstituteUnits => Active is not { } active ? 0
        : (int)Math.Max(0, Math.Min(active.Quantity, (long)(Free + active.Used) * active.Quantity / active.ItemQuantity) - active.Dispensed);

    /// <summary>
    /// The balance after a sale. A substitution of which nothing more can be given, although not all of it was, ends here: otherwise its
    /// broken unit would keep the item open for ever.
    /// </summary>
    public ItemBalance After(int directly, int substitute)
    {
        var next = this with { Directly = Directly + directly, Substitutions = [.. Substitutions.Select(s => s.IsActive ? s with { Dispensed = s.Dispensed + substitute } : s)] };
        return next.Active is { } active && active.Dispensed < active.Quantity && next.SubstituteUnits == 0
            ? next with { Substitutions = [.. next.Substitutions.Select(s => s with { IsActive = false })] }
            : next;
    }
}
