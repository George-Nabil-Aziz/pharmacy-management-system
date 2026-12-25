using System.Globalization;
using FluentAssertions;
using Pharmacy.Modules.Finance.Domain;

namespace Pharmacy.Modules.Finance.Tests;

public class ReportPeriodTests
{
    private static DateOnly Date(string date) => DateOnly.Parse(date, CultureInfo.InvariantCulture);

    [Theory] // US-09-01-AC2, TS-09-002
    [InlineData("Today", "2026-11-09", "2026-11-09")]
    [InlineData("Yesterday", "2026-11-08", "2026-11-08")]
    [InlineData("Last7Days", "2026-11-03", "2026-11-09")]
    [InlineData("Last30Days", "2026-10-11", "2026-11-09")]
    [InlineData("ThisWeek", "2026-11-07", "2026-11-09")]
    [InlineData("LastWeek", "2026-10-31", "2026-11-06")]
    [InlineData("ThisMonth", "2026-11-01", "2026-11-09")]
    [InlineData("LastMonth", "2026-10-01", "2026-10-31")]
    [InlineData("ThisQuarter", "2026-10-01", "2026-11-09")]
    [InlineData("ThisYear", "2026-01-01", "2026-11-09")]
    [InlineData("LastYear", "2025-01-01", "2025-12-31")]
    public void Presets_with_a_week_that_starts_on_Saturday(string preset, string from, string to)
        => ReportPeriod.Of(preset, Date("2026-11-09"), DayOfWeek.Saturday).Should().Be(new ReportPeriod(Date(from), Date(to)));

    [Theory] // TS-09-002 and the edge cases of US-09-01
    [InlineData("ThisWeek", "2026-11-09", DayOfWeek.Sunday, "2026-11-08", "2026-11-09")]
    [InlineData("LastWeek", "2026-11-09", DayOfWeek.Sunday, "2026-11-01", "2026-11-07")]
    [InlineData("ThisWeek", "2026-11-07", DayOfWeek.Saturday, "2026-11-07", "2026-11-07")]
    [InlineData("ThisWeek", "2026-11-06", DayOfWeek.Saturday, "2026-10-31", "2026-11-06")]
    [InlineData("ThisYear", "2026-01-01", DayOfWeek.Saturday, "2026-01-01", "2026-01-01")]
    [InlineData("LastMonth", "2024-03-31", DayOfWeek.Saturday, "2024-02-01", "2024-02-29")]
    [InlineData("LastMonth", "2026-01-15", DayOfWeek.Saturday, "2025-12-01", "2025-12-31")]
    [InlineData("ThisQuarter", "2026-12-31", DayOfWeek.Saturday, "2026-10-01", "2026-12-31")]
    [InlineData("ThisQuarter", "2026-03-31", DayOfWeek.Saturday, "2026-01-01", "2026-03-31")]
    public void Presets_at_the_edges(string preset, string today, DayOfWeek weekStart, string from, string to)
        => ReportPeriod.Of(preset, Date(today), weekStart).Should().Be(new ReportPeriod(Date(from), Date(to)));

    [Fact] // US-09-01-AC4
    public void An_unknown_preset_has_no_period() => ReportPeriod.Of("today", Date("2026-11-09"), DayOfWeek.Saturday).Should().BeNull();

    [Fact] // US-09-01-AC3
    public void Both_ends_count()
    {
        new ReportPeriod(Date("2025-01-01"), Date("2026-11-09")).Days.Should().Be(678);
        new ReportPeriod(Date("2026-11-08"), Date("2026-11-10")).Dates.Should().Equal(Date("2026-11-08"), Date("2026-11-09"), Date("2026-11-10"));
    }
}
