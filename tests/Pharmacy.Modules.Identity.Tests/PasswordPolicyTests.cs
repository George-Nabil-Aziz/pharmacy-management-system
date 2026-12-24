using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Tests;

public class PasswordPolicyTests
{
    private const string Email = "ahmed.samir@example.eg";

    [Theory] // US-01-05-AC2
    [InlineData("abc", "IDENTITY.PASSWORD_TOO_SHORT")]
    [InlineData("abcdefghijk", "IDENTITY.PASSWORD_MISSING_DIGIT")]
    [InlineData("1234567890", "IDENTITY.PASSWORD_MISSING_LETTER")]
    [InlineData("password123", "IDENTITY.PASSWORD_BLOCKLISTED")]
    [InlineData("ahmed.samir99", "IDENTITY.PASSWORD_CONTAINS_EMAIL")]
    public void Violations_are_reported_with_their_rule_code(string password, string expectedCode)
        => PasswordPolicy.Check(password, Email).Should().Contain(expectedCode);

    [Fact]
    public void A_compliant_password_has_no_violations()
        => PasswordPolicy.Check("Nile-Pharma-2026", Email).Should().BeEmpty();

    [Fact]
    public void Blocklist_check_ignores_case()
        => PasswordPolicy.Check("PassWord123", Email).Should().Contain("IDENTITY.PASSWORD_BLOCKLISTED");

    [Fact] // FR-01-012: at least 10,000 entries that the other rules would accept
    public void The_blocked_list_is_long_enough()
        => PasswordPolicy.BlockedCount.Should().BeGreaterThanOrEqualTo(10_000);

    [Theory] // FR-01-012
    [InlineData("1q2w3e4r5t6y")]
    [InlineData("zxcvbnm123")]
    [InlineData("pharmacy123")]
    [InlineData("Pacifico12")] // the last entry of the file
    public void Common_passwords_are_blocked(string password)
        => PasswordPolicy.Check(password, Email).Should().Equal("IDENTITY.PASSWORD_BLOCKLISTED");

    [Fact] // comments of the file are not entries
    public void The_licence_text_of_the_list_is_not_blocked()
        => PasswordPolicy.Check("# MIT License 1", Email).Should().BeEmpty();

    [Theory] // FR-01-012: only a name of 4 or more characters
    [InlineData("ali@example.eg", false)]
    [InlineData("aliy@example.eg", true)]
    public void A_short_name_before_the_at_sign_is_not_checked(string email, bool refused)
        => PasswordPolicy.Check("Aliya-Clinic-77", email).Contains("IDENTITY.PASSWORD_CONTAINS_EMAIL").Should().Be(refused);

    [Fact]
    public void Email_check_ignores_case()
        => PasswordPolicy.Check("AHMED.SAMIR-2026", Email).Should().Contain("IDENTITY.PASSWORD_CONTAINS_EMAIL");

    [Fact] // passwords longer than 128 characters are refused (hashing cost guard)
    public void Very_long_passwords_are_refused()
        => PasswordPolicy.Check(new string('a', 120) + "1234567890", Email).Should().Contain("IDENTITY.PASSWORD_TOO_LONG");

    [Theory]
    [InlineData(" Mona@Example.eg ", "mona@example.eg")]
    [InlineData("MONA@EXAMPLE.EG", "mona@example.eg")]
    public void Emails_are_normalized_by_trimming_and_lower_casing(string input, string expected)
        => EmailAddress.Normalize(input).Should().Be(expected);
}
