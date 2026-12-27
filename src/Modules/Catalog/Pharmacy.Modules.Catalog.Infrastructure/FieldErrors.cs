using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Catalog.Infrastructure;

/// <summary>Collects every invalid field of a request (SPEC-03 §9).</summary>
internal sealed class FieldErrors
{
    private readonly List<(string Field, string Code)> _errors = [];

    public IReadOnlyList<(string Field, string Code)> All => _errors;

    public void Add(string field, string code) => _errors.Add((field, code));

    public void AddIf(bool invalid, string field, string code)
    {
        if (invalid)
        {
            Add(field, code);
        }
    }

    public void Text(string field, string? value, int maxLength, bool required = false)
    {
        AddIf(required && string.IsNullOrWhiteSpace(value), field, "COMMON.REQUIRED");
        AddIf(value?.Trim().Length > maxLength, field, "COMMON.MAX_LENGTH");
    }

    /// <summary>An empty value is valid: every such field has a default.</summary>
    public void OneOf(string field, string? value, IReadOnlyList<string> allowed)
        => AddIf(!string.IsNullOrEmpty(value) && !allowed.Contains(value), field, "COMMON.INVALID_ENUM");

    /// <summary>Reason of a price, classification or status change: 3 to 200 characters (VR-03-018).</summary>
    public void Reason(string? value)
    {
        Text("reason", value, 200);
        AddIf(value.Clean() is not { Length: >= 3 }, "reason", "COMMON.REQUIRED");
    }

    /// <summary>A name that is compared after normalization must contain at least one letter or digit.</summary>
    public void Names(string? nameEn, string? nameAr, int maxLength)
    {
        Text("nameEn", nameEn, maxLength);
        Text("nameAr", nameAr, maxLength);
        AddIf(Domain.TextNormalizer.Normalize(nameEn).Length == 0, "nameEn", "COMMON.REQUIRED");
    }

    public Error? ToError() => _errors.Count == 0 ? null : Errors.Validation([.. _errors]);
}

internal static class Texts
{
    /// <summary>Trimmed text, or null when nothing is left.</summary>
    public static string? Clean(this string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Normalized text for uniqueness and search, or null when nothing is left.</summary>
    public static string? Normalized(this string? value) => Domain.TextNormalizer.Normalize(value) is { Length: > 0 } text ? text : null;
}

internal static class ETags
{
    /// <summary>Null when the update may proceed; the record must be locked by the caller.</summary>
    public static Error? Check(string? ifMatch, string current)
        => ifMatch is null ? Errors.PreconditionRequired : ifMatch == current ? null : Errors.Concurrency;
}
