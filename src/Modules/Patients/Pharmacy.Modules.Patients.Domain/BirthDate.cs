namespace Pharmacy.Modules.Patients.Domain;

/// <summary>An exact date of birth, or only the year when that is all the patient gave (FR-07-003).</summary>
public sealed record BirthDate
{
    private const int MaxAge = 130;

    private BirthDate(DateOnly? date, int? year) => (Date, Year) = (date, year);

    public DateOnly? Date { get; }

    /// <summary>Set only when the exact date is unknown.</summary>
    public int? Year { get; }

    public string Precision => Date is null ? "YearOnly" : "Exact";

    public static BirthDate? FromStored(DateOnly? date, int? year) => date is null && year is null ? null : new BirthDate(date, year);

    /// <summary>
    /// Reads the three ways to enter an age. False when more than one is given or the age is not 0–130 (VR-07-005);
    /// <paramref name="result"/> is null when none is given.
    /// </summary>
    public static bool TryCreate(DateOnly? date, int? year, int? approximateAge, DateOnly today, out BirthDate? result)
    {
        result = null;
        if ((date is null ? 0 : 1) + (year is null ? 0 : 1) + (approximateAge is null ? 0 : 1) > 1 || approximateAge is < 0 or > MaxAge)
        {
            return false;
        }

        result = FromStored(date, year ?? today.Year - approximateAge);
        return result is null || (result.AgeOn(today) is >= 0 and <= MaxAge && !(date > today));
    }

    public int AgeOn(DateOnly today)
    {
        if (Date is not { } date)
        {
            return today.Year - Year!.Value;
        }

        return today.Year - date.Year - (today < date.AddYears(today.Year - date.Year) ? 1 : 0);
    }
}
