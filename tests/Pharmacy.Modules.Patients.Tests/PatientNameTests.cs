using FluentAssertions;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Tests;

public sealed class PatientNameTests
{
    [Theory] // VR-07-001
    [InlineData("منى عبد الله", true)]
    [InlineData("أحمد مُصطفى عليّ", true)]
    [InlineData("Mary-Ann O'Brien Jr.", true)]
    [InlineData("José", true)]
    [InlineData("م", false)]
    [InlineData("--", false)]
    [InlineData("Ali 2", false)]
    [InlineData("علي ٢", false)]
    [InlineData("Ali; Omar", false)]
    [InlineData("Иван", false)]
    [InlineData(null, false)]
    public void Valid_names(string? name, bool valid)
        => PatientName.IsValid(name).Should().Be(valid);

    [Fact]
    public void A_name_has_at_most_150_characters()
    {
        PatientName.IsValid(new string('a', 150)).Should().BeTrue();
        PatientName.IsValid(new string('a', 151)).Should().BeFalse();
    }

    [Theory] // US-07-02-AC3, AC6
    [InlineData("مصطفى أَحمد", "مصطفي,احمد")]
    [InlineData("O'Brien", "brien")]
    [InlineData("أ", "")]
    [InlineData(" ", "")]
    [InlineData(null, "")]
    public void Search_words_are_folded_and_have_two_characters(string? query, string expected)
        => string.Join(',', PatientName.SearchWords(query)).Should().Be(expected);
}
