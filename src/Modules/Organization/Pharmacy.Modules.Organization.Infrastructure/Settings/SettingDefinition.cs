using System.Globalization;
using System.Text.Json;

namespace Pharmacy.Modules.Organization.Infrastructure.Settings;

/// <summary>Where a setting may be written (SPEC-10 §8.4).</summary>
public enum SettingScope
{
    Organization,
    Branch,
    OrgWithBranchOverride,
}

public enum SettingSource
{
    Default,
    Organization,
    Branch,
}

public enum SettingType
{
    Boolean,
    WholeNumber,
    Number,
    Text,
    Enum,
}

/// <summary>One entry of the code-defined settings registry (FR-10-037).</summary>
public sealed record SettingDefinition(
    string Key,
    SettingScope Scope,
    SettingType Type,
    JsonElement Default,
    decimal? Min = null,
    decimal? Max = null,
    int? MaxLength = null,
    IReadOnlyList<string>? Values = null)
{
    public bool AllowsOrganization => Scope is SettingScope.Organization or SettingScope.OrgWithBranchOverride;

    public bool AllowsBranch => Scope is SettingScope.Branch or SettingScope.OrgWithBranchOverride;

    /// <summary>Checks type and constraints; returns an error message, or null when the value is valid.</summary>
    public string? Validate(JsonElement value)
    {
        switch (Type)
        {
            case SettingType.Boolean:
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : "must be true or false";

            case SettingType.WholeNumber:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var whole))
                {
                    return "must be a whole number";
                }

                return OutOfRange(whole);

            case SettingType.Number:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var number))
                {
                    return "must be a number";
                }

                return OutOfRange(number);

            case SettingType.Text:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return "must be text";
                }

                return MaxLength is not null && value.GetString()!.Length > MaxLength
                    ? string.Create(CultureInfo.InvariantCulture, $"must be at most {MaxLength} characters")
                    : null;

            case SettingType.Enum:
                return value.ValueKind == JsonValueKind.String && Values!.Contains(value.GetString()!, StringComparer.Ordinal)
                    ? null
                    : $"must be one of: {string.Join(", ", Values!)}";

            default:
                return "has an unsupported type";
        }
    }

    private string? OutOfRange(decimal number)
    {
        if (Min is not null && number < Min)
        {
            return string.Create(CultureInfo.InvariantCulture, $"must be at least {Min}");
        }

        return Max is not null && number > Max
            ? string.Create(CultureInfo.InvariantCulture, $"must be at most {Max}")
            : null;
    }
}
