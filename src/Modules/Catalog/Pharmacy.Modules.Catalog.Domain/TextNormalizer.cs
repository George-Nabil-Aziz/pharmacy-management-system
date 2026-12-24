using System.Globalization;
using System.Text;

namespace Pharmacy.Modules.Catalog.Domain;

/// <summary>
/// The one normalization of SPEC-03 §13.1, used for stored search text, search queries and name uniqueness, so
/// spelling variants of the same Arabic or Latin word compare equal.
/// </summary>
public static class TextNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var result = new StringBuilder(text.Length);

        // Compatibility decomposition splits a letter from its marks (é, أ, ؤ), so dropping the marks folds both scripts.
        foreach (var c in text.Normalize(NormalizationForm.FormKD))
        {
            switch (char.GetUnicodeCategory(c))
            {
                case UnicodeCategory.NonSpacingMark or UnicodeCategory.Format:
                    break;
                case UnicodeCategory.DecimalDigitNumber:
                    result.Append((char)('0' + (int)char.GetNumericValue(c)));
                    break;
                default:
                    if (c == '\u0640') // tatweel
                    {
                        break;
                    }

                    if (char.IsLetterOrDigit(c) || char.IsSurrogate(c) || c is '%' or '/' or '.')
                    {
                        result.Append(Fold(char.ToLowerInvariant(c)));
                    }
                    else if (result.Length > 0 && result[^1] != ' ')
                    {
                        result.Append(' ');
                    }

                    break;
            }
        }

        return result.ToString().TrimEnd();
    }

    private static char Fold(char c) => c switch
    {
        'ٱ' => 'ا',
        'ى' => 'ي',
        'ة' => 'ه',
        _ => c,
    };
}
