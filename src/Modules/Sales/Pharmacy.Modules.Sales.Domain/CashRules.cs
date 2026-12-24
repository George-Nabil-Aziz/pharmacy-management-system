namespace Pharmacy.Modules.Sales.Domain;

/// <summary>How many notes or coins of one value were counted.</summary>
public sealed record DenominationCount(decimal Denomination, int Count);

/// <summary>Limits and calculations of cash sessions (SPEC-06 §9).</summary>
public static class CashRules
{
    private static readonly decimal[] Denominations = [200m, 100m, 50m, 20m, 10m, 5m, 1m, 0.50m, 0.25m];

    /// <summary>VR-06-023.</summary>
    public static bool IsOpeningFloat(decimal? amount) => IsAmount(amount, 0m, 100_000m);

    /// <summary>VR-06-026.</summary>
    public static bool IsMovementAmount(decimal? amount) => IsAmount(amount, 0.01m, 100_000m);

    /// <summary>VR-06-024: the denominations are optional, but when given they must add up to the counted cash.</summary>
    public static bool IsCount(decimal? counted, IReadOnlyList<DenominationCount>? denominations)
        => IsAmount(counted, 0m, 10_000_000m)
            && (denominations is null
                || (denominations.All(d => d is { Count: >= 0 } && Denominations.Contains(d.Denomination))
                    && denominations.DistinctBy(d => d.Denomination).Count() == denominations.Count
                    && denominations.Sum(d => d.Denomination * d.Count) == counted));

    /// <summary>FR-06-024: such a difference needs a note and is reported to the managers.</summary>
    public static bool IsAboveTolerance(decimal variance, decimal tolerance) => Math.Abs(variance) > tolerance;

    private static bool IsAmount(decimal? amount, decimal min, decimal max)
        => amount is { } value && value >= min && value <= max && decimal.Round(value, 2) == value;
}
