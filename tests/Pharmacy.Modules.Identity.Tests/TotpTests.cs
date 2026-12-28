using System.Text;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Tests;

/// <summary>US-01-18: the codes of the authenticator, checked against the published test vectors.</summary>
public sealed class TotpTests
{
    private static readonly byte[] RfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory] // RFC 6238, appendix B, SHA-1. The RFC prints 8 digits; a code of 6 digits is their end.
    [InlineData(59, "94287082")]
    [InlineData(1111111109, "07081804")]
    [InlineData(1111111111, "14050471")]
    [InlineData(1234567890, "89005924")]
    [InlineData(2000000000, "69279037")]
    [InlineData(20000000000, "65353130")]
    public void The_codes_are_those_of_the_standard(long seconds, string expected)
        => Totp.CodeOf(RfcSecret, Totp.StepOf(DateTimeOffset.FromUnixTimeSeconds(seconds))).Should().Be(expected[2..]);

    [Theory] // RFC 4226, appendix D
    [InlineData(0, "755224")]
    [InlineData(1, "287082")]
    [InlineData(5, "254676")]
    [InlineData(9, "520489")]
    public void The_codes_of_the_counter_are_those_of_the_standard(long counter, string expected) => Totp.CodeOf(RfcSecret, counter).Should().Be(expected);

    [Fact] // US-01-18-AC3 and its edge case: one step of difference, and no step twice
    public void Only_the_present_step_and_its_neighbours_count_and_none_of_them_twice()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_015);
        var current = Totp.StepOf(now);
        string At(long offset) => Totp.CodeOf(RfcSecret, current + offset);

        new long[] { -1, 0, 1 }.Select(o => Totp.FindStep(RfcSecret, At(o), now, null)).Should().Equal(current - 1, current, current + 1);
        Totp.FindStep(RfcSecret, At(-2), now, null).Should().BeNull();
        Totp.FindStep(RfcSecret, At(2), now, null).Should().BeNull();
        Totp.FindStep(RfcSecret, At(0), now, lastUsedStep: current).Should().BeNull("it was used");
        Totp.FindStep(RfcSecret, At(-1), now, lastUsedStep: current).Should().BeNull("it is older than the used one");
        Totp.FindStep(RfcSecret, At(1), now, lastUsedStep: current).Should().Be(current + 1);
        Totp.FindStep(RfcSecret, "", now, null).Should().BeNull();
        Totp.FindStep(RfcSecret, "٧٥٥٢٢٤", now, null).Should().BeNull();
    }

    [Theory] // RFC 4648, section 10
    [InlineData("", "")]
    [InlineData("f", "MY")]
    [InlineData("fo", "MZXQ")]
    [InlineData("foo", "MZXW6")]
    [InlineData("foob", "MZXW6YQ")]
    [InlineData("foobar", "MZXW6YTBOI")]
    public void Base32_is_that_of_the_standard(string text, string expected) => Base32.Encode(Encoding.ASCII.GetBytes(text)).Should().Be(expected);

    [Fact] // US-01-18-AC1: 160 bits
    public void The_address_for_the_QR_code_has_what_the_applications_need()
    {
        Totp.CreateSecret().Should().HaveCount(20).And.NotEqual(Totp.CreateSecret());
        Totp.Uri("صيدلية النور", "mona+1@example.eg", RfcSecret).Should().StartWith("otpauth://totp/%D8%B5").And
            .EndWith(":mona%2B1%40example.eg?secret=GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ&issuer=%D8%B5%D9%8A%D8%AF%D9%84%D9%8A%D8%A9%20%D8%A7%D9%84%D9%86%D9%88%D8%B1&algorithm=SHA1&digits=6&period=30");
    }

    [Fact] // VR-01-017
    public void Recovery_codes_are_ten_different_ones_and_are_read_as_people_type_them()
    {
        var codes = RecoveryCode.CreateSet();

        codes.Should().HaveCount(10).And.OnlyHaveUniqueItems().And.OnlyContain(c => c.Length == 11 && c[5] == '-');
        RecoveryCode.Normalize(" abcde fghij ").Should().Be("ABCDEFGHIJ").And.Be(RecoveryCode.Normalize("ABCDE-FGHIJ"));
        foreach (var wrong in new[] { null, "", "123456", "ABCDE-FGHI1", "ABCDE-FGHIJK" })
        {
            RecoveryCode.Normalize(wrong).Should().BeNull();
        }
    }

    [Fact] // US-01-19-AC1
    public void The_rule_covers_owners_managers_and_custom_roles_with_their_power()
    {
        MfaPolicy.AppliesTo(new HashSet<string> { SystemRoles.Owner }, []).Should().BeTrue();
        MfaPolicy.AppliesTo(new HashSet<string> { SystemRoles.Cashier, SystemRoles.Manager }, []).Should().BeTrue();
        MfaPolicy.AppliesTo(new HashSet<string> { SystemRoles.Pharmacist }, ["sales.sales.void"]).Should().BeFalse();
        MfaPolicy.AppliesTo(new HashSet<string>(), ["identity.users.reset-password"]).Should().BeTrue();
        MfaPolicy.AppliesTo(new HashSet<string>(), SystemRoles.PermissionsOf(SystemRoles.Manager)).Should().BeTrue();
    }
}
