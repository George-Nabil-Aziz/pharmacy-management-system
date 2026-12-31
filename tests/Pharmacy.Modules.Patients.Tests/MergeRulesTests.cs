using FluentAssertions;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Tests;

public sealed class MergeRulesTests
{
    [Theory] // US-07-15-AC3, TS-07-098: the same rule for both purposes
    [InlineData("Granted", "Granted", "Granted")]
    [InlineData("Granted", "Withdrawn", "Withdrawn")]
    [InlineData("Withdrawn", "Granted", "Withdrawn")]
    [InlineData("Withdrawn", "Withdrawn", "Withdrawn")]
    [InlineData("Granted", null, "Withdrawn")]
    [InlineData(null, "Granted", "Withdrawn")]
    [InlineData(null, "Withdrawn", "Withdrawn")]
    [InlineData(null, null, null)]
    public void The_most_restrictive_consent_counts(string? target, string? source, string? expected) => MergeRules.Consent(target, source).Should().Be(expected);

    [Theory] // US-07-15-AC1: the allergy status of the target
    [InlineData("Unknown", "HasAllergies", true, "HasAllergies")]
    [InlineData("NoKnownAllergies", "HasAllergies", true, "HasAllergies")]
    [InlineData("NoKnownAllergies", "NoKnownAllergies", false, "NoKnownAllergies")]
    [InlineData("NoKnownAllergies", "Unknown", false, "Unknown")]
    [InlineData("Unknown", "NoKnownAllergies", false, "Unknown")]
    [InlineData("Unknown", "Unknown", false, "Unknown")]
    public void A_file_never_says_more_than_both_records(string target, string source, bool hasActive, string expected) => MergeRules.AllergyStatus(target, source, hasActive).Should().Be(expected);
}
