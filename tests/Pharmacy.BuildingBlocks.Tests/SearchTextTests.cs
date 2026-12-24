using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Tests;

public sealed class SearchTextTests
{
    [Theory] // US-07-02-AC3, TS-07-011, US-05-01 edge case (Arabic search)
    [InlineData("أحمد مُصطفى عليّ", "احمد مصطفي علي")]
    [InlineData("إبراهيم", "ابراهيم")]
    [InlineData("آمال", "امال")]
    [InlineData("ٱلرحمن", "الرحمن")]
    [InlineData("فاطمة", "فاطمه")]
    [InlineData("مؤمن", "مومن")]
    [InlineData("هانئ", "هاني")]
    [InlineData("محـــمد", "محمد")]
    [InlineData("  Ibn   SINA\tPharma ", "ibn sina pharma")]
    [InlineData("José", "jose")]
    [InlineData("El-Sayed (Giza)", "el sayed giza")]
    [InlineData("٠١٢ ۳٤", "012 34")]
    [InlineData("--", "")]
    [InlineData(null, "")]
    public void Normalize_folds_variants_of_the_same_text(string? text, string expected)
        => SearchText.Normalize(text).Should().Be(expected);

    [Theory]
    [InlineData("200-123 456", "200123456")]
    [InlineData("+20 (10) ١٢٣٤", "+20101234")]
    [InlineData("\u200e0101\u202c", "0101")] // direction marks copied from an Arabic page
    [InlineData(null, "")]
    public void CompactNumber_keeps_only_the_number(string? text, string expected)
        => SearchText.CompactNumber(text).Should().Be(expected);

    [Theory]
    [InlineData("sara@example.eg", true)]
    [InlineData("sara.h+rx@mail.example.com", true)]
    [InlineData("sara@", false)]
    [InlineData("sara@example", false)]
    [InlineData("sara@example..eg", false)]
    [InlineData("Sara <sara@example.eg>", false)]
    public void Email_addresses(string email, bool valid)
        => EmailFormat.IsValid(email).Should().Be(valid);
}
