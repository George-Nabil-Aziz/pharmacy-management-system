namespace Pharmacy.Modules.Prescriptions.Domain;

/// <summary>A decision to give <paramref name="Quantity"/> units of another medicine for <paramref name="ItemQuantity"/> units of the item (US-08-16).</summary>
/// <param name="Dispensed">Units of the substitute that the patient has. With a rounded pack it can be more than <paramref name="Quantity"/>.</param>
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
/// <para>
/// A whole pack counts completely, also the part that was above the rest when it was given: after the void of an earlier sale the
/// patient still has all of it, so that part is no longer above the rest.
/// </para>
/// </summary>
/// <param name="Directly">What the patient has of the prescribed medicine. With a rounded pack it can be more than <paramref name="Prescribed"/>.</param>
/// <param name="Substitutions">All of this fill; at most one is active.</param>
public sealed record ItemBalance(int Prescribed, int Directly, IReadOnlyList<SubstitutionBalance> Substitutions)
{
    public SubstitutionBalance? Active => Substitutions.FirstOrDefault(s => s.IsActive);

    /// <summary>What the prescription shows as remaining.</summary>
    public int Remaining => Math.Max(0, Prescribed - Directly - Substitutions.Sum(s => s.Counted));

    /// <summary>What can be given of the prescribed medicine, or covered by a new substitution.</summary>
    public int Free => Math.Max(0, Prescribed - Directly - Substitutions.Sum(s => s.Used));

    /// <summary>Units of the active substitute that can be given; 0 without one.</summary>
    public int SubstituteUnits
    {
        get
        {
            if (Active is not { } active)
            {
                return 0;
            }

            var left = Math.Max(0, Prescribed - Directly - Substitutions.Where(s => !s.IsActive).Sum(s => s.Used));
            return (int)Math.Max(0, Math.Min(active.Quantity, (long)left * active.Quantity / active.ItemQuantity) - active.Dispensed);
        }
    }

    /// <summary>The balance after a sale of these quantities, whole packs included.</summary>
    public ItemBalance After(int directly, int substitute)
        => (this with { Directly = Directly + directly, Substitutions = [.. Substitutions.Select(s => s.IsActive ? s with { Dispensed = s.Dispensed + substitute } : s)] }).Settled();

    /// <summary>
    /// A unit of the item was begun with the substitute, and nothing more can be given of either: the substitution ends, which counts the
    /// unit as given. Otherwise it would keep the item open for ever. It can happen with a sale and with a void.
    /// </summary>
    public ItemBalance Settled()
        => Active is not null && SubstituteUnits == 0 && Remaining > Free ? this with { Substitutions = [.. Substitutions.Select(s => s with { IsActive = false })] } : this;
}
