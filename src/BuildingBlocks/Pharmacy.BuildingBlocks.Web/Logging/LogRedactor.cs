using System.Text.RegularExpressions;

namespace Pharmacy.BuildingBlocks.Web.Logging;

/// <summary>Removes tokens, passwords and secrets from text before it is logged (NFR-G-10).</summary>
public static partial class LogRedactor
{
    public const string Mask = "***";

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+")]
    private static partial Regex JwtPattern();

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9._~+/=-]+")]
    private static partial Regex BearerPattern();

    // password=..., "password":"...", refreshToken: ..., client_secret=...
    [GeneratedRegex("""(?i)(?<key>["']?(?:password|passwd|pwd|secret|client_secret|token|access_?token|refresh_?token|api_?key)["']?\s*[:=]\s*)(?<value>"[^"]*"|'[^']*'|[^\s&,;}]+)""")]
    private static partial Regex KeyValuePattern();

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = JwtPattern().Replace(text, Mask);
        result = BearerPattern().Replace(result, $"Bearer {Mask}");
        result = KeyValuePattern().Replace(result, m => m.Groups["key"].Value + (m.Groups["value"].Value.StartsWith('"') ? $"\"{Mask}\"" : Mask));
        return result;
    }

    /// <summary>True for property names that must never be logged in clear (Password, Token, Secret, ...).</summary>
    public static bool IsSensitiveName(string name)
        => name.Contains("password", StringComparison.OrdinalIgnoreCase)
           || name.Contains("secret", StringComparison.OrdinalIgnoreCase)
           || name.Contains("token", StringComparison.OrdinalIgnoreCase)
           || name.Contains("apikey", StringComparison.OrdinalIgnoreCase);
}
