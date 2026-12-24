using System.Globalization;
using System.Text;

namespace Pharmacy.BuildingBlocks.Domain;

/// <summary>Text folding for searches (SPEC-03 §13.1, FR-07-007); apply it to the stored text and to the search term.</summary>
public static class SearchText
{
    /// <summary>
    /// Lower case without diacritics or tatweel, with the Arabic letter variants unified (أإآٱ→ا, ى→ي, ة→ه, ؤ→و, ئ→ي),
    /// Arabic-Indic digits as 0–9 and every run of other characters as one space.
    /// </summary>
    public static string Normalize(string? text)
    {
        var result = new StringBuilder();
        // Decomposition separates the hamza, madda and accents from their letter, so removing marks folds the letter too.
        foreach (var c in (text ?? string.Empty).Normalize(NormalizationForm.FormKD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (c == 'ـ' || category is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                result.Append(c switch
                {
                    'ٱ' => 'ا',
                    'ى' => 'ي',
                    'ة' => 'ه',
                    _ => char.ToLowerInvariant(FoldDigit(c)),
                });
            }
            else if (result.Length > 0 && result[^1] != ' ')
            {
                result.Append(' ');
            }
        }

        return result.ToString().TrimEnd();
    }

    /// <summary>A phone, tax or identity number as typed, without spaces, hyphens, brackets or invisible marks and with 0–9 digits.</summary>
    public static string CompactNumber(string? text)
        => string.Concat((text ?? string.Empty)
            .Where(c => !char.IsWhiteSpace(c) && c is not ('-' or '(' or ')') && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format)
            .Select(FoldDigit));

    private static char FoldDigit(char c)
        => CharUnicodeInfo.GetDecimalDigitValue(c) is >= 0 and var digit ? (char)('0' + digit) : c;
}
