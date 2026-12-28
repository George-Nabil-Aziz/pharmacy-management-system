using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Encrypts the secrets of the authenticators and hashes the recovery codes, with a key from the configuration (<c>Auth:MfaKey</c>,
/// 32 bytes in base64), so a copy of the database alone gives nobody a code. Without a key two-step sign-in is not available, and an
/// account that already uses it cannot sign in: the way back is in docs/operations/RUNBOOK.md.
/// </summary>
public sealed partial class MfaKey
{
    private const int KeyLength = 32;
    private const int NonceLength = 12;
    private const int TagLength = 16;

    private readonly byte[]? _secretKey;
    private readonly byte[]? _codeKey;

    private MfaKey(byte[]? key)
    {
        if (key is not null)
        {
            _secretKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, KeyLength, info: "pharmacy/mfa/secret/v1"u8.ToArray());
            _codeKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, KeyLength, info: "pharmacy/mfa/recovery-code/v1"u8.ToArray());
        }
    }

    public bool IsAvailable => _secretKey is not null;

    public static MfaKey CreateRandom() => new(RandomNumberGenerator.GetBytes(KeyLength));

    /// <summary>In Testing a new key for every start; in Development it is in the settings, so an enrolled account survives a restart.</summary>
    public static MfaKey From(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration["Auth:MfaKey"];
        if (string.IsNullOrWhiteSpace(text))
        {
            return environment.IsEnvironment("Testing") ? CreateRandom() : new MfaKey(null);
        }

        var key = new byte[KeyLength];
        return Convert.TryFromBase64String(text.Trim(), key, out var length) && length == KeyLength
            ? new MfaKey(key)
            : throw new InvalidOperationException("Auth:MfaKey must be 32 bytes in base64.");
    }

    /// <summary>The user is part of what is authenticated, so an encrypted secret does not work in the row of somebody else.</summary>
    public byte[] Encrypt(ReadOnlySpan<byte> secret, Guid userId)
    {
        var result = new byte[NonceLength + TagLength + secret.Length];
        var nonce = result.AsSpan(0, NonceLength);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_secretKey!, TagLength);
        aes.Encrypt(nonce, secret, result.AsSpan(NonceLength + TagLength), result.AsSpan(NonceLength, TagLength), userId.ToByteArray());
        return result;
    }

    /// <summary>Null when the secret was encrypted with another key or was changed.</summary>
    public byte[]? Decrypt(byte[] encrypted, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(encrypted);
        if (_secretKey is null || encrypted.Length != NonceLength + TagLength + Totp.SecretLength)
        {
            return null;
        }

        var secret = new byte[Totp.SecretLength];
        using var aes = new AesGcm(_secretKey, TagLength);
        try
        {
            aes.Decrypt(encrypted.AsSpan(0, NonceLength), encrypted.AsSpan(NonceLength + TagLength), encrypted.AsSpan(NonceLength, TagLength), secret, userId.ToByteArray());
            return secret;
        }
        catch (AuthenticationTagMismatchException)
        {
            return null;
        }
    }

    /// <param name="code">In the form of <see cref="RecoveryCode.Normalize"/>.</param>
    public string HashRecoveryCode(string code) => Convert.ToHexStringLower(HMACSHA256.HashData(_codeKey!, Encoding.ASCII.GetBytes(code)));

    /// <summary>Says at the start when the feature is off, because nobody would notice it otherwise.</summary>
    public void LogState(ILogger logger)
    {
        if (!IsAvailable)
        {
            LogOff(logger);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Two-step sign-in is OFF: Auth:MfaKey is not configured. scripts/server/add-mfa-key.ps1 adds a key")]
    private static partial void LogOff(ILogger logger);
}
