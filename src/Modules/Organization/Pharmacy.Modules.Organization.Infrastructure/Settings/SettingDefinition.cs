using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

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

    /// <summary>A decimal string with at most two decimals, like every amount in the API (API-DESIGN §3).</summary>
    Money,
    Text,
    Enum,

    /// <summary>An object with one percentage for each system role.</summary>
    PercentPerRole,

    /// <summary>The id of another record, or null.</summary>
    Reference,
}

/// <summary>One entry of the code-defined settings registry (FR-10-037).</summary>
public sealed partial record SettingDefinition(
    string Key,
    SettingScope Scope,
    SettingType Type,
    JsonElement Default,
    decimal? Min = null,
    decimal? Max = null,
    int? MaxLength = null,
    IReadOnlyList<string>? Values = null)
{
    [GeneratedRegex(@"^[0-9]{1,17}(\.[0-9]{1,2})?$")]
    private static partial Regex MoneyPattern();

    public bool AllowsOrganization => Scope is SettingScope.Organization or SettingScope.OrgWithBranchOverride;

    public bool AllowsBranch => Scope is SettingScope.Branch or SettingScope.OrgWithBranchOverride;

    /// <summary>Checks the type and the constraints of a value.</summary>
    public bool IsValid(JsonElement value) => Type switch
    {
        SettingType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        SettingType.WholeNumber => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var whole) && InRange(whole),
        SettingType.Money => value.ValueKind == JsonValueKind.String && MoneyPattern().IsMatch(value.GetString()!) && InRange(decimal.Parse(value.GetString()!, CultureInfo.InvariantCulture)),
        SettingType.Text => value.ValueKind == JsonValueKind.String && value.GetString()!.Length <= MaxLength,
        SettingType.Enum => value.ValueKind == JsonValueKind.String && Values!.Contains(value.GetString()!, StringComparer.Ordinal),
        SettingType.PercentPerRole => value.ValueKind == JsonValueKind.Object
            && value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(Default.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal))
            && value.EnumerateObject().All(p => p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetDecimal(out var percent) && InRange(percent)),
        SettingType.Reference => value.ValueKind == JsonValueKind.Null || (value.ValueKind == JsonValueKind.String && value.TryGetGuid(out _)),
        _ => false,
    };

    private bool InRange(decimal number) => !(number < Min) && !(number > Max);
}
