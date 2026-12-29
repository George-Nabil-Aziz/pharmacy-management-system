namespace Pharmacy.Modules.Finance.Domain;

/// <summary>The rules of the analytics (US-09-22, FR-09-049, FR-09-050).</summary>
public static class Analytics
{
    /// <summary>The sales of these days before today are the measure of the forecast.</summary>
    public const int DemandDays = 90;

    /// <param name="cumulativeShare">Percent of the net sales of this medicine and all that sold more, with 2 decimals. Null without positive net sales.</param>
    public static string AbcClass(decimal? cumulativeShare) => cumulativeShare switch { <= 80.00m => "A", <= 95.00m => "B", _ => "C" };

    /// <summary>
    /// How many units of each batch will probably be left when it expires. The batch that expires first is sold first, so what an earlier batch
    /// takes of the demand is not there for a later one.
    /// </summary>
    /// <param name="batches">Of one medicine, the first to expire first. Days until the expiry date, on which a batch can no longer be sold.</param>
    /// <param name="soldUnits">Of the last <see cref="DemandDays"/> days.</param>
    public static IReadOnlyList<int> UnsoldAtExpiry(IReadOnlyList<(int Days, int OnHand)> batches, long soldUnits)
    {
        ArgumentNullException.ThrowIfNull(batches);
        var (left, taken) = (new List<int>(batches.Count), 0L);
        foreach (var (days, onHand) in batches)
        {
            var sold = (int)Math.Clamp((soldUnits * days / DemandDays) - taken, 0, onHand); // whole units: half a unit is not sold
            taken += sold;
            left.Add(onHand - sold);
        }

        return left;
    }

    /// <summary>In percent, or null when there was nothing to compare with.</summary>
    public static decimal? ChangePct(decimal now, decimal before) => before <= 0 ? null : decimal.Round((now - before) * 100 / before, 2, MidpointRounding.AwayFromZero) + 0.00m;

    /// <summary>The first day of the day, week or month that a date belongs to.</summary>
    public static DateOnly BucketOf(DateOnly date, string granularity, DayOfWeek weekStart) => granularity switch
    {
        "week" => date.AddDays(-((7 + (int)date.DayOfWeek - (int)weekStart) % 7)),
        "month" => new DateOnly(date.Year, date.Month, 1),
        _ => date,
    };
}
