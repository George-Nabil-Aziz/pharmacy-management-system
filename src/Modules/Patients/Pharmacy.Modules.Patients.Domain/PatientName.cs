using System.Globalization;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Patients.Domain;

public static class PatientName
{
    /// <summary>VR-07-001: 2–150 characters; Arabic or Latin letters with their marks, spaces and <c>. ' -</c>.</summary>
    public static bool IsValid(string? name)
        => name is { Length: >= 2 and <= 150 } && name.All(IsAllowed) && name.Count(char.IsLetter) >= 2;

    /// <summary>The words of a name search with at least 2 characters (FR-07-007). Empty means the search term is too short.</summary>
    public static IReadOnlyList<string> SearchWords(string? query)
        => [.. SearchText.Normalize(query).Split(' ').Where(w => w.Length >= 2)];

    private static bool IsAllowed(char c)
        => c is ' ' or '.' or '\'' or '-'
           || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark
           || (char.IsLetter(c) && c is < '\u0250' or (>= '\u0600' and <= '\u06FF') or (>= '\u0750' and <= '\u077F'));
}
