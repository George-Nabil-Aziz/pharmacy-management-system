using FluentAssertions;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.BuildingBlocks.Tests;

public class BusinessCalendarTests
{
    private const string Cairo = "Africa/Cairo";

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static BusinessCalendar At(string utcIso) => new(new FixedTimeProvider(DateTimeOffset.Parse(utcIso, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact] // BR-G-23: Cairo is UTC+2 in November, so 22:30Z is already 00:30 on the next local day
    public void Business_date_uses_branch_time_zone_after_local_midnight()
        => At("2026-11-08T22:30:00Z").BusinessDateNow(Cairo).Should().Be(new DateOnly(2026, 11, 9));

    [Fact]
    public void Business_date_uses_branch_time_zone_before_local_midnight()
        => At("2026-11-08T21:30:00Z").BusinessDateNow(Cairo).Should().Be(new DateOnly(2026, 11, 8));

    [Fact] // US-04-04-AC4: a batch expiring "today" in Cairo is expired from 00:00 local, even while UTC is still yesterday
    public void Batch_expiring_on_the_business_date_is_expired()
    {
        var expiry = new DateOnly(2026, 11, 9);

        At("2026-11-08T22:30:00Z").IsExpired(expiry, Cairo).Should().BeTrue();
        At("2026-11-08T21:30:00Z").IsExpired(expiry, Cairo).Should().BeFalse();
    }

    [Fact]
    public void Do_not_sell_window_excludes_batches_expiring_within_the_window()
    {
        var calendar = At("2026-11-09T10:00:00Z"); // business date 2026-11-09

        calendar.IsWithinDoNotSellWindow(new DateOnly(2026, 12, 9), windowDays: 30, Cairo).Should().BeTrue();
        calendar.IsWithinDoNotSellWindow(new DateOnly(2026, 12, 10), windowDays: 30, Cairo).Should().BeFalse();
    }

    [Fact]
    public void Business_date_of_an_arbitrary_instant()
        => At("2026-01-01T00:00:00Z").BusinessDateOf(DateTimeOffset.Parse("2026-06-30T21:30:00Z", System.Globalization.CultureInfo.InvariantCulture), Cairo)
            .Should().Be(new DateOnly(2026, 7, 1)); // Cairo observes DST (UTC+3) in summer

    [Fact]
    public void Unknown_time_zone_throws_a_clear_error()
    {
        var act = () => At("2026-11-09T10:00:00Z").BusinessDateNow("Mars/Olympus");

        act.Should().Throw<ArgumentException>().WithMessage("*Mars/Olympus*");
    }
}
