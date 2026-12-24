using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Issues ES256 access tokens (15 minutes) and opaque refresh tokens (ADR-005). One signing key from configuration;
/// the rotation schedule is deferred (DEFERRED-SCOPE D-12).
/// </summary>
public sealed class TokenService(ECDsa signingKey, string issuer, TimeProvider clock)
{
    public static readonly TimeSpan AccessTokenLifetime = TimeSpan.FromMinutes(15);

    public string Audience => issuer;

    public string CreateAccessToken(Guid userId, Guid organizationId, Guid sessionId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = issuer,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.Add(AccessTokenLifetime),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = userId.ToString(),
                ["org"] = organizationId.ToString(),
                ["sid"] = sessionId.ToString(),
                ["jti"] = Guid.NewGuid().ToString("N"),
            },
            SigningCredentials = new SigningCredentials(new ECDsaSecurityKey(signingKey), SecurityAlgorithms.EcdsaSha256),
        };

        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <summary>A 256-bit random opaque token for refresh cookies and e-mail links (base64url). Only its SHA-256 hash is stored.</summary>
    public static string CreateToken() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value)));
}
