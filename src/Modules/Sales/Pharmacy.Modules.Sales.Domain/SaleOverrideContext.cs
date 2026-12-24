
namespace Pharmacy.Modules.Sales.Domain;

/// <summary>
/// What a manager approves for a completed sale, in the style of <see cref="DiscountOverrideContext"/>. The answers of the API
/// contain the hash the POS needs, so the browser never has to compute it. Test vectors: <c>pricing-vectors.json</c>.
/// </summary>
public static class SaleOverrideContext
{
    /// <summary><c>SaleVoid|{sale id, lower case with hyphens}</c>.</summary>
    public static string VoidText(Guid saleId) => $"SaleVoid|{saleId:D}";

    /// <summary>SHA-256 of a context text as 64 lower-case hexadecimal characters.</summary>
    public static string Hash(string text) => DiscountOverrideContext.HashOf(text);
}
