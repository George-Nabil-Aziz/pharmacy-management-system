using System.Net.Mail;
using System.Text.RegularExpressions;

namespace Pharmacy.Modules.Identity.Domain;

/// <summary>Format rules of the user fields (SPEC-01 VR-01-001, VR-01-008, VR-01-009, VR-01-010).</summary>
public static partial class UserFields
{
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s.]+$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"^[\p{L}\p{M} .'\-]{2,100}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^\+[1-9][0-9]{7,14}$")]
    private static partial Regex E164Pattern();

    [GeneratedRegex("^01[0125][0-9]{8}$")]
    private static partial Regex EgyptianMobilePattern();

    /// <param name="email">A normalized e-mail (<see cref="EmailAddress.Normalize"/>).</param>
    public static bool IsEmail(string email)
        => email is { Length: <= 254 } && EmailPattern().IsMatch(email) && MailAddress.TryCreate(email, out var parsed) && parsed.Address == email;

    public static bool IsFullName(string? name) => name is not null && NamePattern().IsMatch(name) && name.Any(char.IsLetter);

    /// <summary>2 to 60 characters without control characters (VR-01-011).</summary>
    public static bool IsRoleName(string? name) => name?.Trim() is { Length: >= 2 and <= 60 } text && !text.Any(char.IsControl);

    public static bool IsLanguage(string? language) => language is "ar" or "en";

    /// <summary>E.164 form of an international number or an Egyptian mobile number; null when it is neither.</summary>
    public static string? ToE164(string phone)
    {
        ArgumentNullException.ThrowIfNull(phone);
        return E164Pattern().IsMatch(phone) ? phone : EgyptianMobilePattern().IsMatch(phone) ? "+2" + phone : null;
    }
}
