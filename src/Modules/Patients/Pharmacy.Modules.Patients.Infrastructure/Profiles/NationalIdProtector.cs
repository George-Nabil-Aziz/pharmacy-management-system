using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Pharmacy.Modules.Patients.Infrastructure.Profiles;

/// <summary>
/// Encrypts national IDs with AES-256-GCM. The key is the setting <c>Encryption:NationalIdKey</c> (32 bytes as base64), so a copy
/// of the database alone shows no number (NFR-07-007). Organization and patient are part of the authentication: a value that was
/// copied to another row does not open.
/// </summary>
public sealed partial class NationalIdProtector
{
    public const string KeySetting = "Encryption:NationalIdKey";
    private const byte Version = 1;
    private const int KeySize = 32, NonceSize = 12, TagSize = 16, HeaderSize = 1 + NonceSize + TagSize;

    private readonly byte[]? _key;
    private readonly ILogger<NationalIdProtector> _logger;

    public NationalIdProtector(IConfiguration configuration, IHostEnvironment environment, ILogger<NationalIdProtector> logger)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        _logger = logger;
        var text = configuration[KeySetting];
        var key = new byte[KeySize];
        if (!string.IsNullOrWhiteSpace(text) && Convert.TryFromBase64String(text, key, out var length) && length == KeySize)
        {
            _key = key;
        }
        else if (string.IsNullOrWhiteSpace(text) && (environment.IsDevelopment() || environment.IsEnvironment("Testing")))
        {
            _key = SHA256.HashData("Pharmacy, development only"u8); // the same after a restart, and no secret
        }
    }

    /// <summary>Null when the server has no valid key.</summary>
    public byte[]? Protect(Guid organizationId, Guid patientId, string nationalId)
    {
        ArgumentNullException.ThrowIfNull(nationalId);
        if (_key is null)
        {
            LogNoKey(KeySetting);
            return null;
        }

        var plain = Encoding.ASCII.GetBytes(nationalId);
        var result = new byte[HeaderSize + plain.Length];
        result[0] = Version;
        var nonce = result.AsSpan(1, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, result.AsSpan(HeaderSize), result.AsSpan(1 + NonceSize, TagSize), Context(organizationId, patientId));
        return result;
    }

    /// <summary>Null when the server has no valid key, or another one than the value was encrypted with.</summary>
    public string? Reveal(Guid organizationId, Guid patientId, byte[] encrypted)
    {
        ArgumentNullException.ThrowIfNull(encrypted);
        if (_key is null || encrypted.Length <= HeaderSize || encrypted[0] != Version)
        {
            LogNoKey(KeySetting);
            return null;
        }

        var plain = new byte[encrypted.Length - HeaderSize];
        try
        {
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(encrypted.AsSpan(1, NonceSize), encrypted.AsSpan(HeaderSize), encrypted.AsSpan(1 + NonceSize, TagSize), plain, Context(organizationId, patientId));
            return Encoding.ASCII.GetString(plain);
        }
        catch (AuthenticationTagMismatchException)
        {
            LogNoKey(KeySetting);
            return null;
        }
    }

    private static byte[] Context(Guid organizationId, Guid patientId) => [.. organizationId.ToByteArray(), .. patientId.ToByteArray()];

    [LoggerMessage(Level = LogLevel.Error, Message = "A national ID could not be encrypted or read: {Setting} is missing or is not the key it was encrypted with.")]
    private partial void LogNoKey(string setting);
}
