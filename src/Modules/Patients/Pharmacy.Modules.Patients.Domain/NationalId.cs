using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Patients.Domain;

/// <summary>The Egyptian national ID. It is only stored when the organization decided to collect it (BR-07-015).</summary>
public static class NationalId
{
    /// <summary>The 14 digits as 0–9, or null when the input is something else (VR-07-008).</summary>
    public static string? Normalize(string? input)
    {
        var digits = SearchText.CompactNumber(input);
        return digits.Length == 14 && digits.All(char.IsAsciiDigit) ? digits : null;
    }

    /// <param name="lastFour">The only part that is stored readable.</param>
    public static string Mask(string lastFour) => new string('•', 10) + lastFour;
}
