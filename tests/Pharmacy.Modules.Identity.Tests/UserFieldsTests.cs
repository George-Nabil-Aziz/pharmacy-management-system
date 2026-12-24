using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Tests;

public class UserFieldsTests
{
    [Theory] // VR-01-001
    [InlineData("mona@example.eg", true)]
    [InlineData("mona.adel+pos@mail.example.eg", true)]
    [InlineData("mona@example", false)]
    [InlineData("mona example@example.eg", false)]
    [InlineData("a,b@example.eg", false)]
    [InlineData("<mona@example.eg>", false)]
    [InlineData("", false)]
    public void Email(string value, bool valid) => UserFields.IsEmail(value).Should().Be(valid);

    [Theory] // VR-01-008
    [InlineData("Sara Adel", true)]
    [InlineData("سارة عادل", true)]
    [InlineData("O'Neil-Smith Jr.", true)]
    [InlineData("S", false)]
    [InlineData("Sara2", false)]
    [InlineData("....", false)]
    [InlineData(null, false)]
    public void Full_name(string? value, bool valid) => UserFields.IsFullName(value).Should().Be(valid);

    [Theory] // VR-01-009: stored as E.164
    [InlineData("01012345678", "+201012345678")]
    [InlineData("+201012345678", "+201012345678")]
    [InlineData("01312345678", null)]
    [InlineData("12345", null)]
    public void Phone(string value, string? expected) => UserFields.ToE164(value).Should().Be(expected);
}
