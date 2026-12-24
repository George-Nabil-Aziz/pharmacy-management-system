using System.Text.RegularExpressions;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Patients.Domain;

/// <summary>Patient phone numbers in E.164 form (FR-07-002, VR-07-002).</summary>
public static partial class PatientPhone
{
    [GeneratedRegex(@"\A(?:\+20|0020|20|0)(1[0125][0-9]{8})\z")]
    private static partial Regex EgyptianMobile();

    // Other countries need the plus sign; +20 numbers must be a mobile, so they do not match here.
    [GeneratedRegex(@"\A\+(?!20)[1-9][0-9]{7,14}\z")]
    private static partial Regex International();

    /// <summary>The complete number as <c>+…</c>, or null when it is not valid.</summary>
    public static string? Normalize(string? input)
    {
        var number = SearchText.CompactNumber(input);
        var egyptian = EgyptianMobile().Match(number);
        return egyptian.Success ? "+20" + egyptian.Groups[1].Value : International().IsMatch(number) ? number : null;
    }

    /// <summary>The digits of an incomplete number (at least 6) to search by the end of the number (FR-07-006), or null.</summary>
    public static string? Suffix(string? input)
    {
        var number = SearchText.CompactNumber(input);
        return number.Length is >= 6 and <= 15 && number.All(char.IsAsciiDigit) ? number : null;
    }

    /// <summary>Only the last four digits stay visible (FR-07-009). The number of dots says nothing about the real length.</summary>
    public static string Mask(string phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        return "•••••••" + phone[^4..];
    }
}
