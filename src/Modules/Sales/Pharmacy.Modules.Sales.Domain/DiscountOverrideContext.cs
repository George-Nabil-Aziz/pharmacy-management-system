using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Pharmacy.Modules.Sales.Domain;

/// <summary>
/// What a manager approves for a discount above the limit: up to this percentage in this cart. The POS sends the hash when
/// it asks for the approval (<c>contextHash</c>) and the sale computes it again. The cart id is a UUID the POS creates for
/// each new cart; the cart may still change after the approval. Test vectors: <c>pricing-vectors.json</c>.
/// </summary>
public static class DiscountOverrideContext
{
    /// <summary><c>DiscountAboveLimit|{cart id, lower case with hyphens}|{percent with 2 decimals and a point}</c>.</summary>
    public static string Text(Guid cartId, decimal approvedPercent)
        => string.Create(CultureInfo.InvariantCulture, $"DiscountAboveLimit|{cartId:D}|{approvedPercent:F2}");

    /// <summary>SHA-256 of the UTF-8 text as 64 lower-case hexadecimal characters.</summary>
    public static string Hash(Guid cartId, decimal approvedPercent)
        => HashOf(Text(cartId, approvedPercent));

    internal static string HashOf(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
