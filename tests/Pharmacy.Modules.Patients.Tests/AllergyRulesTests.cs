using FluentAssertions;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Tests;

public sealed class AllergyRulesTests
{
    private static readonly Guid Amoxicillin = Guid.NewGuid(), Clavulanic = Guid.NewGuid(), Ampicillin = Guid.NewGuid();

    [Fact] // US-07-07-AC1, AC2, AC3, TS-07-047, BR-07-008: the same ingredient only, never a related one or a text
    public void Only_the_same_ingredient_matches()
    {
        var (both, related, unknown) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (toAmoxicillin, toClavulanic, freeText) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var matches = AllergyRules.Match(
            [(both, [Amoxicillin, Clavulanic]), (related, [Ampicillin]), (unknown, [])],
            [(toAmoxicillin, Amoxicillin), (toClavulanic, Clavulanic), (freeText, null)]);

        matches.Should().Equal((both, toAmoxicillin), (both, toClavulanic)); // each needs its own acknowledgement
    }

    [Theory] // US-07-07-AC7, BR-07-010
    [InlineData("PrescriberConfirmed", null, true)]
    [InlineData("PatientConfirmedTolerance", "Took it last year", true)]
    [InlineData("AllergyRecordIncorrect", "abc", false)]
    [InlineData("Other", null, false)]
    [InlineData("Other", "abcd", false)]
    [InlineData("Other", "abcde", true)]
    public void A_reason_text_is_needed_for_other(string code, string? text, bool valid)
    {
        AllergyRules.IsReason(code).Should().BeTrue();
        AllergyRules.IsReasonText(code, text).Should().Be(valid);
    }

    [Fact]
    public void Unknown_reasons_and_long_texts_are_refused()
    {
        AllergyRules.IsReason("Whatever").Should().BeFalse();
        AllergyRules.IsReason(null).Should().BeFalse();
        AllergyRules.IsReasonText("Other", new string('x', 500)).Should().BeTrue();
        AllergyRules.IsReasonText("Other", new string('x', 501)).Should().BeFalse();
    }
}
