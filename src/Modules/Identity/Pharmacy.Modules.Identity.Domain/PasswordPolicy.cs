namespace Pharmacy.Modules.Identity.Domain;

/// <summary>
/// Password rules of SPEC-01 (US-01-05): 10 to 128 characters, at least one letter and one digit, not a commonly
/// used password, and not containing the local part of the user's e-mail. Reuse of the last 5 passwords is checked
/// separately against the stored history. Returns every violated rule so the UI can show all of them at once.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 10;
    public const int MaxLength = 128;
    public const int HistoryDepth = 5;

    // A small built-in list of the most common passwords; a larger list can be loaded later (breached-password check is P2).
    private static readonly HashSet<string> Blocklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "password1", "password12", "password123", "password1234", "123456789a", "qwerty123456",
        "qwertyuiop1", "1q2w3e4r5t", "iloveyou123", "admin12345", "welcome123", "letmein1234", "pharmacy123",
        "abc1234567", "a123456789", "changeme123", "p@ssw0rd123", "passw0rd123",
    };

    public static IReadOnlyList<string> Check(string password, string email)
    {
        ArgumentNullException.ThrowIfNull(password);
        var violations = new List<string>();

        if (password.Length < MinLength)
        {
            violations.Add("IDENTITY.PASSWORD_TOO_SHORT");
        }

        if (password.Length > MaxLength)
        {
            violations.Add("IDENTITY.PASSWORD_TOO_LONG");
        }

        if (!password.Any(char.IsDigit))
        {
            violations.Add("IDENTITY.PASSWORD_MISSING_DIGIT");
        }

        if (!password.Any(char.IsLetter))
        {
            violations.Add("IDENTITY.PASSWORD_MISSING_LETTER");
        }

        if (Blocklist.Contains(password))
        {
            violations.Add("IDENTITY.PASSWORD_BLOCKLISTED");
        }

        var localPart = EmailAddress.Normalize(email ?? string.Empty).Split('@')[0];
        if (localPart.Length >= 3 && password.Contains(localPart, StringComparison.OrdinalIgnoreCase))
        {
            violations.Add("IDENTITY.PASSWORD_CONTAINS_EMAIL");
        }

        return violations;
    }
}

public static class EmailAddress
{
    /// <summary>Login identity: trimmed and lower-cased (US-01-02-AC1).</summary>
    public static string Normalize(string email) => (email ?? string.Empty).Trim().ToLowerInvariant();
}
