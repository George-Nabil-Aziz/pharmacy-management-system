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
