using FluentAssertions;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Tests;

/// <summary>SPEC-03 §13.1 (TS-03-002, TS-03-067).</summary>
public class TextNormalizerTests
{
    [Theory]
    [InlineData("  PARACETAMOL ", "paracetamol")] // US-03-01-AC2
    [InlineData("بنادوْل", "بنادول")] // tashkeel
    [InlineData("بـــنادول", "بنادول")] // tatweel
    [InlineData("أإآٱ", "اااا")]
    [InlineData("ى ة ؤ ئ", "ي ه و ي")]
    [InlineData("٥٠٠ ۵۰۰", "500 500")]
    [InlineData("Crème  Spéciale", "creme speciale")]
    [InlineData("Co-Amoxiclav (625)", "co amoxiclav 625")]
    [InlineData("Vitamin C 5%  500 mg/5 mL 2.5", "vitamin c 5% 500 mg/5 ml 2.5")]
    [InlineData("Paracetamol + Caffeine", "paracetamol caffeine")]
    [InlineData("\u200Fبنادول\u200F", "بنادول")] // invisible direction mark from a copied text
    [InlineData("\uFE91\uFEE8\uFE8E", "بنا")] // Arabic presentation forms
    [InlineData(" - ", "")]
    [InlineData(null, "")]
    public void Text_is_normalized(string? input, string expected) => TextNormalizer.Normalize(input).Should().Be(expected);

    [Fact]
    public void Normalizing_twice_changes_nothing()
    {
        var once = TextNormalizer.Normalize("أُوجمنتين ١ جم / Augmentin® 1g");
        TextNormalizer.Normalize(once).Should().Be(once);
    }
}
