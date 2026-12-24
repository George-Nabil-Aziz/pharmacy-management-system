using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Pharmacy.Modules.Organization.Domain;

/// <summary>Field rules of the organization and branch profiles (SPEC-02 §9).</summary>
public static partial class ProfileRules
{
    [GeneratedRegex("^[A-Z][A-Z0-9]{2,7}$")]
    private static partial Regex BranchCode();

    [GeneratedRegex(@"^(\+20|0)(1[0125][0-9]{8}|[2-9][0-9]{7,8})$")]
    private static partial Regex EgyptianPhone();

    [GeneratedRegex("^[0-9]{9}$")]
    private static partial Regex TaxNumber();

    [GeneratedRegex("^[A-Za-z0-9/-]{1,30}$")]
    private static partial Regex CommercialNumber();

    /// <summary>The 27 governorates of Egypt; the web app translates them.</summary>
    public static IReadOnlySet<string> Governorates { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "Alexandria", "Aswan", "Asyut", "Beheira", "Beni Suef", "Cairo", "Dakahlia", "Damietta", "Faiyum", "Gharbia", "Giza",
        "Ismailia", "Kafr El Sheikh", "Luxor", "Matrouh", "Minya", "Monufia", "New Valley", "North Sinai", "Port Said",
        "Qalyubia", "Qena", "Red Sea", "Sharqia", "Sohag", "South Sinai", "Suez",
    };

    public static bool IsBranchCode(string? value) => value is not null && BranchCode().IsMatch(value);

    public static bool IsPhone(string? value) => value is not null && EgyptianPhone().IsMatch(value);

    public static bool IsTaxRegistrationNumber(string value) => TaxNumber().IsMatch(value);

    public static bool IsCommercialRegistrationNumber(string value) => CommercialNumber().IsMatch(value);

    public static bool IsEmail(string? value) => value?.Length <= 254 && MailAddress.TryCreate(value, out var parsed) && parsed.Address == value;

    /// <summary>Accepts IANA ids only (Africa/Cairo); Windows ids and free text such as "Cairo" are refused.</summary>
    public static bool IsTimeZone(string? value)
        => value?.Contains('/', StringComparison.Ordinal) == true && TimeZoneInfo.TryFindSystemTimeZoneById(value, out _);
}
