using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Inventory.Infrastructure;

/// <summary>Collects every invalid field of a request (SPEC-04 §9).</summary>
internal sealed class FieldErrors
{
    private readonly List<(string Field, string Code)> _errors = [];

    public void AddIf(bool invalid, string field, string code)
    {
        if (invalid)
        {
            _errors.Add((field, code));
        }
    }

    public Error? ToError() => _errors.Count == 0 ? null : Errors.Validation([.. _errors]);
}

internal static class Texts
{
    /// <summary>Trimmed text, or null when nothing is left.</summary>
    public static string? Clean(this string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>A LIKE pattern for texts that start with <paramref name="prefix"/>.</summary>
    public static string StartsWithPattern(string prefix)
        => prefix.Replace("\\", @"\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
