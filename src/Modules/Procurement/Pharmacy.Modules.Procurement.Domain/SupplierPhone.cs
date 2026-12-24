using System.Text.RegularExpressions;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Procurement.Domain;

/// <summary>Egyptian mobile and landline numbers of suppliers and their contacts (VR-05-005).</summary>
public static partial class SupplierPhone
{
    // A number that starts like a mobile (010, 011, 012) but is too short is a typing mistake, not a landline.
    [GeneratedRegex(@"\A(?:\+20|0020|0)(1[0125][0-9]{8}|(?!1[012])[0-9]{8,9})\z")]
    private static partial Regex Pattern();

    /// <summary>The number as <c>+20…</c>, or null when it is not a valid Egyptian number.</summary>
    public static string? Normalize(string? input)
    {
        var match = Pattern().Match(SearchText.CompactNumber(input));
        return match.Success ? "+20" + match.Groups[1].Value : null;
    }
}
