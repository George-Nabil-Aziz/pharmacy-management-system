using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Pharmacy.Modules.Identity.Domain;

/// <summary>Time-based one-time passwords (RFC 6238 on RFC 4226): HMAC-SHA-1, 6 digits, a new code every 30 seconds. Every authenticator application supports exactly this.</summary>
public static class Totp
{
    public const int SecretLength = 20; // 160 bits
    private const int StepSeconds = 30;
    private const int Digits = 6;

    public static byte[] CreateSecret() => RandomNumberGenerator.GetBytes(SecretLength);

    /// <summary>Number of the 30-second step; two codes of one step are equal.</summary>
    public static long StepOf(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    public static string CodeOf(ReadOnlySpan<byte> secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
#pragma warning disable CA5350 // The standard and the authenticator applications use SHA-1; its weakness against collisions does not matter in an HMAC.
        HMACSHA1.HashData(secret, counter, hash);
#pragma warning restore CA5350
        var number = BinaryPrimitives.ReadInt32BigEndian(hash[(hash[^1] & 0xF)..]) & 0x7FFFFFFF;
        return (number % 1_000_000).ToString($"D{Digits}", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The step whose code this is, or null. Clocks may differ by one step. A step up to <paramref name="lastUsedStep"/> is never
    /// accepted again. Takes the same time for every wrong code.
    /// </summary>
    public static long? FindStep(ReadOnlySpan<byte> secret, string code, DateTimeOffset now, long? lastUsedStep)
    {
        ArgumentNullException.ThrowIfNull(code);
        long? found = null;
        var (given, current) = (Encoding.UTF8.GetBytes(code), StepOf(now));
        for (var step = current - 1; step <= current + 1; step++)
        {
            if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(CodeOf(secret, step)), given) && !(step <= lastUsedStep))
            {
                found = step;
            }
        }

        return found;
    }

    /// <summary>The address in the QR code. Authenticator applications show <paramref name="issuer"/> and <paramref name="account"/>.</summary>
    public static string Uri(string issuer, string account, ReadOnlySpan<byte> secret)
    {
        var name = System.Uri.EscapeDataString(issuer);
        return $"otpauth://totp/{name}:{System.Uri.EscapeDataString(account)}?secret={Base32.Encode(secret)}&issuer={name}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
    }

    public static bool IsCode(string? text) => text is { Length: Digits } && text.All(char.IsAsciiDigit);
}

/// <summary>Base32 of RFC 4648 without padding: what people can read aloud and type.</summary>
public static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Encode(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder((bytes.Length * 8 + 4) / 5);
        var (buffer, bits) = (0, 0);
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits -= 5)) & 31]);
            }

            buffer &= (1 << bits) - 1;
        }

        return bits == 0 ? text.ToString() : text.Append(Alphabet[(buffer << (5 - bits)) & 31]).ToString();
    }

    public static bool Contains(char c) => Alphabet.Contains(c, StringComparison.Ordinal);

    /// <summary>Random characters, 5 bits each.</summary>
    public static string Random(int length) => RandomNumberGenerator.GetString(Alphabet, length);
}

/// <summary>The codes for the day the telephone is lost: <c>XXXXX-XXXXX</c>, 50 random bits each, every one works once.</summary>
public static class RecoveryCode
{
    public const int Count = 10;
    private const int Half = 5;

    public static IReadOnlyList<string> CreateSet()
        => [.. Enumerable.Range(0, Count).Select(_ => $"{Base32.Random(Half)}-{Base32.Random(Half)}")];

    /// <summary>The form that is hashed, from what somebody typed: small letters, spaces and a missing dash are fine. Null when it cannot be such a code.</summary>
    public static string? Normalize(string? text)
    {
        var letters = (text ?? "").Where(c => c is not ('-' or ' ')).Select(char.ToUpperInvariant).ToArray();
        return letters.Length == 2 * Half && letters.All(Base32.Contains) ? new string(letters) : null;
    }
}

/// <summary>Who has to use two-step sign-in when the pharmacy requires it (FR-01-043).</summary>
public static class MfaPolicy
{
    // A custom role with one of these can change who may do what, like a manager or an owner. Otherwise a copy of the manager would escape the rule.
    private static readonly HashSet<string> Privileged = new(StringComparer.Ordinal)
    {
        "identity.users.create", "identity.users.update", "identity.users.deactivate", "identity.users.reset-password", "identity.roles.manage",
        "org.branch-assignments.manage", "settings.organization.manage",
    };

    public static bool AppliesTo(IReadOnlySet<string> systemRoles, IEnumerable<string> customPermissions)
    {
        ArgumentNullException.ThrowIfNull(systemRoles);
        return systemRoles.Contains(SystemRoles.Owner) || systemRoles.Contains(SystemRoles.Manager) || customPermissions.Any(Privileged.Contains);
    }
}
