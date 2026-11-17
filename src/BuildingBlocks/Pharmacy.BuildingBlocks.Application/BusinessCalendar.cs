using System.Globalization;

namespace Pharmacy.BuildingBlocks.Application;

/// <summary>
/// Business-date rules (BR-G-23): timestamps are stored in UTC, but expiry checks, cash sessions and reports use
/// the business date of the branch time zone (default <c>Africa/Cairo</c>).
/// </summary>
public interface IBusinessCalendar
{
    DateOnly BusinessDateNow(string timeZoneId);

    DateOnly BusinessDateOf(DateTimeOffset instant, string timeZoneId);

    /// <summary>BR-G-07: a batch is expired when its expiry date is on or before the branch business date.</summary>
    bool IsExpired(DateOnly expiryDate, string timeZoneId);

    /// <summary>
    /// True when the batch expires on or before <c>businessDate + windowDays</c>; such batches are excluded from sales
    /// (BR-G-27 do-not-sell window).
    /// </summary>
    bool IsWithinDoNotSellWindow(DateOnly expiryDate, int windowDays, string timeZoneId);
}

public sealed class BusinessCalendar(TimeProvider timeProvider) : IBusinessCalendar
{
    public DateOnly BusinessDateNow(string timeZoneId) => BusinessDateOf(timeProvider.GetUtcNow(), timeZoneId);

    public DateOnly BusinessDateOf(DateTimeOffset instant, string timeZoneId)
    {
        var zone = Resolve(timeZoneId);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);
    }

    public bool IsExpired(DateOnly expiryDate, string timeZoneId) => expiryDate <= BusinessDateNow(timeZoneId);

    public bool IsWithinDoNotSellWindow(DateOnly expiryDate, int windowDays, string timeZoneId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(windowDays);
        return expiryDate <= BusinessDateNow(timeZoneId).AddDays(windowDays);
    }

    private static TimeZoneInfo Resolve(string timeZoneId)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException ex)
        {
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Unknown time zone '{timeZoneId}'."), nameof(timeZoneId), ex);
        }
    }
}
