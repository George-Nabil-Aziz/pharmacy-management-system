using FluentAssertions;
using Pharmacy.Modules.Patients.Domain;

namespace Pharmacy.Modules.Patients.Tests;

public sealed class ConditionRulesTests
{
    [Theory] // US-07-08-AC5, TS-07-062, VR-07-019
    [InlineData(1975, 1980, false)]
    [InlineData(1980, 1980, true)]
    [InlineData(2026, 1980, true)]
    [InlineData(2027, 1980, false)]
    [InlineData(1896, null, true)]
    [InlineData(1895, null, false)]
    [InlineData(null, 1980, true)]
    public void A_condition_begins_between_birth_and_today(int? year, int? birthYear, bool valid)
        => ConditionRules.IsOnsetYear(year, birthYear, 2026).Should().Be(valid);

    [Theory] // US-07-08 edge case: free labels
    [InlineData("I10", "ICD-10", true)]
    [InlineData("I10", null, true)]
    [InlineData(null, null, true)]
    [InlineData(null, "ICD-10", false)]
    [InlineData("123456789012345678901", null, false)]
    [InlineData("1", "1234567890123456789012345678901", false)]
    public void A_code_system_needs_a_code(string? code, string? system, bool valid)
        => ConditionRules.IsCode(code, system).Should().Be(valid);
}

public sealed class NoteThreadsTests
{
    [Fact] // US-07-09-AC2 and the amendment of an amendment
    public void Amendments_follow_their_note_and_the_newest_note_is_first()
    {
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        (int Note, int? Amends)[] notes = [(0, null), (1, null), (2, 0), (3, 2), (4, 0), (5, null)];

        NoteThreads.InOrder(notes, n => ids[n.Note], n => n.Amends is { } a ? ids[a] : null).Select(n => n.Note).Should().Equal(5, 1, 0, 2, 3, 4);
    }
}
