namespace Pharmacy.Modules.Sales.Infrastructure;

internal static class Text
{
    /// <summary>Trimmed text; empty becomes null.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
