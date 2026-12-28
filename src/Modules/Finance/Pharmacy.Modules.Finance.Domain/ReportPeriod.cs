namespace Pharmacy.Modules.Finance.Domain;

/// <summary>Business dates of a branch, both included.</summary>
public sealed record ReportPeriod(DateOnly From, DateOnly To)
{
    /// <summary>VR-09-003: the longest period that is answered at once.</summary>
    public const int MaxDays = 366;

    /// <summary>VR-09-004: the longest period of a background file, five years.</summary>
    public const int MaxExportDays = 1827;

    public int Days => To.DayNumber - From.DayNumber + 1;

    public IEnumerable<DateOnly> Dates => Enumerable.Range(0, Days).Select(From.AddDays);

    /// <summary>Few periods that contain all these dates, none longer than <paramref name="maxDays"/>. Dates less than a week apart are in one period.</summary>
    public static IEnumerable<ReportPeriod> Covering(IEnumerable<DateOnly> dates, int maxDays)
    {
        ReportPeriod? period = null;
        foreach (var date in dates.Order())
        {
            if (period is not null && date <= period.To.AddDays(7) && date < period.From.AddDays(maxDays))
            {
                period = period with { To = date };
                continue;
            }

            if (period is not null)
            {
                yield return period;
            }

            period = new ReportPeriod(date, date);
        }

        if (period is not null)
        {
            yield return period;
        }
    }

    /// <summary>The period of a preset (FR-09-003), or null when it does not exist. A period that is still running ends today.</summary>
    public static ReportPeriod? Of(string preset, DateOnly today, DayOfWeek weekStart)
    {
        var week = today.AddDays(-((7 + (int)today.DayOfWeek - (int)weekStart) % 7));
        var month = new DateOnly(today.Year, today.Month, 1);
        var year = new DateOnly(today.Year, 1, 1);
        return preset switch
        {
            "Today" => new(today, today),
            "Yesterday" => new(today.AddDays(-1), today.AddDays(-1)),
            "Last7Days" => new(today.AddDays(-6), today),
            "Last30Days" => new(today.AddDays(-29), today),
            "ThisWeek" => new(week, today),
            "LastWeek" => new(week.AddDays(-7), week.AddDays(-1)),
            "ThisMonth" => new(month, today),
            "LastMonth" => new(month.AddMonths(-1), month.AddDays(-1)),
            "ThisQuarter" => new(year.AddMonths((today.Month - 1) / 3 * 3), today),
            "ThisYear" => new(year, today),
            "LastYear" => new(year.AddYears(-1), year.AddDays(-1)),
            _ => null,
        };
    }
}
