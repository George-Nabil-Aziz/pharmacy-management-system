using System.Globalization;

namespace Pharmacy.Modules.Sales.Domain;

/// <summary>
/// What a manager approves for a completed sale, in the style of <see cref="DiscountOverrideContext"/>. The answers of the API
/// contain the hash the POS needs, so the browser never has to compute it. Test vectors: <c>pricing-vectors.json</c>.
/// </summary>
public static class SaleOverrideContext
{
    /// <summary><c>SaleVoid|{sale id, lower case with hyphens}</c>.</summary>
    public static string VoidText(Guid saleId) => $"SaleVoid|{saleId:D}";

    /// <summary><c>ReturnApproval|{sale id}|{refund total}|{allocation id}:{base units},…</c> in the order of the allocation ids: this return and no other.</summary>
    public static string ReturnText(Guid saleId, decimal refundTotal, IEnumerable<(Guid AllocationId, int Quantity)> lines)
        => string.Create(CultureInfo.InvariantCulture, $"ReturnApproval|{saleId:D}|{refundTotal:F2}|{string.Join(',', lines.Select(l => $"{l.AllocationId:D}:{l.Quantity}").Order(StringComparer.Ordinal))}");

    /// <summary><c>RefundMethod|{sale id}|Card:{amount},Cash:{amount}</c> with the methods that are used.</summary>
    public static string RefundText(Guid saleId, IEnumerable<Refund> refunds)
        => $"RefundMethod|{saleId:D}|{string.Join(',', refunds.GroupBy(r => r.Method!).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key}:{g.Sum(r => r.Amount!.Value):F2}")))}";

    /// <summary>SHA-256 of a context text as 64 lower-case hexadecimal characters.</summary>
    public static string Hash(string text) => DiscountOverrideContext.HashOf(text);
}
