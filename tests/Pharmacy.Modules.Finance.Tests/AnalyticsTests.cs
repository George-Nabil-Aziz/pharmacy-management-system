using FluentAssertions;
using Pharmacy.Modules.Finance.Domain;

namespace Pharmacy.Modules.Finance.Tests;

/// <summary>The rules of the analytics (US-09-22).</summary>
public sealed class AnalyticsTests
{
    [Theory] // US-09-22-AC1, FR-09-049
    [InlineData("0.01", "A")]
    [InlineData("80.00", "A")]
    [InlineData("80.01", "B")]
    [InlineData("95.00", "B")]
    [InlineData("95.01", "C")]
    [InlineData(null, "C")]
    public void The_class_follows_the_cumulative_share(string? share, string expected)
        => Analytics.AbcClass(share is null ? null : decimal.Parse(share, System.Globalization.CultureInfo.InvariantCulture)).Should().Be(expected);

    [Fact] // US-09-22-AC1, FR-09-050
    public void What_cannot_be_sold_before_the_expiry_is_left()
    {
        Unsold(90, (30, 100)).Should().Equal(70); // one a day
        Unsold(90, (30, 30)).Should().Equal(0);
        Unsold(0, (700, 5)).Should().Equal(5);
        Unsold(100, (10, 20)).Should().Equal(9); // 11.1 are sold: no half units
        Unsold(90, (30, 40), (60, 40)).Should().Equal([10, 10], "the first batch uses the demand of its 30 days");
        Unsold(90, (30, 10), (60, 40)).Should().Equal([0, 0], "what the first one does not need stays for the second");
        Unsold(90, (0, 7)).Should().Equal(7);

        static IReadOnlyList<int> Unsold(long sold, params (int, int)[] batches) => Analytics.UnsoldAtExpiry(batches, sold);
    }

    [Fact] // US-09-22-AC1, FR-09-050
    public void Dates_belong_to_a_day_a_week_or_a_month()
    {
        var monday = new DateOnly(2026, 11, 9);
        Analytics.BucketOf(monday, "day", DayOfWeek.Saturday).Should().Be(monday);
        Analytics.BucketOf(monday, "week", DayOfWeek.Saturday).Should().Be(new DateOnly(2026, 11, 7));
        Analytics.BucketOf(monday, "week", DayOfWeek.Sunday).Should().Be(new DateOnly(2026, 11, 8));
        Analytics.BucketOf(monday, "month", DayOfWeek.Saturday).Should().Be(new DateOnly(2026, 11, 1));
        Analytics.ChangePct(150, 120).Should().Be(25);
        Analytics.ChangePct(100, 0).Should().BeNull();
        Analytics.ChangePct(2, 3).Should().Be(-33.33m);
    }
}
