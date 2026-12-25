using Pharmacy.Modules.Organization.Domain;

namespace Pharmacy.Modules.Organization.Infrastructure;

/// <summary>Checks shared by the organization and branch profiles; each problem is a field and a code (SPEC-02 §9).</summary>
internal static class ContactFields
{
    /// <summary>Trimmed text, or null when nothing is left.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public static string? CleanPhone(string? value) => Clean(value?.Replace(" ", "", StringComparison.Ordinal));

    public static bool HasLength(string? value, int min, int max) => value is not null && value.Length >= min && value.Length <= max;

    public static IEnumerable<(string Field, string Code)> Check(string? nameAr, string? nameEn, string? governorate, string? city, string? addressLine, string? phone)
    {
        if (!HasLength(nameAr, 2, 150) || nameAr!.Any(char.IsControl)) yield return ("nameAr", "ORG.NAME_INVALID");
        if (!HasLength(nameEn, 2, 150) || nameEn!.Any(char.IsControl)) yield return ("nameEn", "ORG.NAME_INVALID");
        if (governorate is null || !ProfileRules.Governorates.Contains(governorate)) yield return ("governorate", "ORG.ADDRESS_INVALID");
        if (!HasLength(city, 2, 100)) yield return ("city", "ORG.ADDRESS_INVALID");
        if (!HasLength(addressLine, 5, 250)) yield return ("addressLine", "ORG.ADDRESS_INVALID");
        if (!ProfileRules.IsPhone(phone)) yield return ("phone", "ORG.PHONE_INVALID");
    }
}
