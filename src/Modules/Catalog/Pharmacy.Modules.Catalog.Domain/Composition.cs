using System.Globalization;

namespace Pharmacy.Modules.Catalog.Domain;

/// <summary>Amount of one active ingredient, for example 500 mg.</summary>
public sealed record Strength(decimal Value, string Unit);

/// <summary>Rules of the active-ingredient composition of a medicine (US-03-05).</summary>
public static class Composition
{
    public const int MaxIngredients = 10;
    private const int MaxTextLength = 100;

    /// <summary>SPEC-03 §8.4.</summary>
    public static IReadOnlyList<string> StrengthUnits { get; } =
        ["mg", "g", "mcg", "IU", "mL", "%", "mg/mL", "mg/5mL", "mcg/mL", "IU/mL", "mg/g", "mcg/dose", "mg/dose"];

    public static bool IsValidStrength(decimal value) => value is > 0 and <= 999_999.9999m && decimal.Round(value, 4) == value;

    /// <summary>Display text such as <c>500 mg / 65 mg</c>; null without ingredients.</summary>
    public static string? StrengthText(IReadOnlyList<Strength> strengths)
    {
        ArgumentNullException.ThrowIfNull(strengths);
        if (strengths.Count == 0)
        {
            return null;
        }

        var text = string.Join(" / ", strengths.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Value:0.####} {s.Unit}")));
        return text.Length <= MaxTextLength ? text : text[..(MaxTextLength - 1)] + "…";
    }

    /// <summary>
    /// The text after the composition changed. A text the user typed stays; an empty or composed one is composed again,
    /// otherwise the old strength would remain on the medicine.
    /// </summary>
    public static string? StrengthTextAfterChange(string? current, IReadOnlyList<Strength> before, IReadOnlyList<Strength> after)
        => current is null || current == StrengthText(before) ? StrengthText(after) : current;
}
