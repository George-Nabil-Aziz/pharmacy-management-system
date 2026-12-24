using System.Collections.Frozen;

namespace Pharmacy.Modules.Identity.Domain;

/// <summary>
/// Password rules of SPEC-01 (US-01-05): 10 to 128 characters, at least one letter and one digit, not a commonly
/// used password (blocked-passwords.txt), and not containing the local part of the user's e-mail. Reuse of the last 5 passwords is checked
/// separately against the stored history. Returns every violated rule so the UI can show all of them at once.
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 10;
    public const int MaxLength = 128;
    public const int HistoryDepth = 5;

    /// <summary>Shorter names before the @ would refuse too many good passwords (FR-01-012).</summary>
    private const int MinLocalPartLength = 4;

    // Obvious in this place, but not in the public list.
    private static readonly string[] AlsoBlocked = ["pharmacy123", "pharmacy1234", "saydaleya123", "letmein1234", "p@ssw0rd123", "passw0rd123"];

    private static readonly Lazy<FrozenSet<string>> Blocked = new(ReadBlocked);

    public static int BlockedCount => Blocked.Value.Count;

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

        if (Blocked.Value.Contains(password))
        {
            violations.Add("IDENTITY.PASSWORD_BLOCKLISTED");
        }

        var localPart = EmailAddress.Normalize(email ?? string.Empty).Split('@')[0];
        if (localPart.Length >= MinLocalPartLength && password.Contains(localPart, StringComparison.OrdinalIgnoreCase))
        {
            violations.Add("IDENTITY.PASSWORD_CONTAINS_EMAIL");
        }

        return violations;
    }

    private static FrozenSet<string> ReadBlocked()
    {
        using var reader = new StreamReader(typeof(PasswordPolicy).Assembly.GetManifestResourceStream("blocked-passwords.txt")!);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => l[0] != '#')
            .Concat(AlsoBlocked).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }
}

public static class EmailAddress
{
    /// <summary>Login identity: trimmed and lower-cased (US-01-02-AC1).</summary>
    public static string Normalize(string email) => (email ?? string.Empty).Trim().ToLowerInvariant();
}
