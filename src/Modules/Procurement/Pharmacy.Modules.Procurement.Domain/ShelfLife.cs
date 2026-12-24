namespace Pharmacy.Modules.Procurement.Domain;

public enum ShelfLifeResult
{
    Accepted,

    /// <summary>Accepted only from a user with the override permission, with a reason (FR-05-014).</summary>
    BelowMinimum,

    /// <summary>Never accepted (FR-05-013).</summary>
    Expired,
}

/// <summary>Whether delivered stock lasts long enough (BR-05-007). Dates are business dates of the branch.</summary>
public static class ShelfLife
{
    public static int RemainingDays(DateOnly expiryDate, DateOnly businessDate) => expiryDate.DayNumber - businessDate.DayNumber;

    public static ShelfLifeResult Check(DateOnly expiryDate, DateOnly businessDate, int minimumDays)
        => RemainingDays(expiryDate, businessDate) switch
        {
            <= 0 => ShelfLifeResult.Expired,
            var days when days < minimumDays => ShelfLifeResult.BelowMinimum,
            _ => ShelfLifeResult.Accepted,
        };
}
