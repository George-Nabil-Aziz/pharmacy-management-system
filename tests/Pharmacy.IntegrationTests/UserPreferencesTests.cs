using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-20: language and theme of each user.</summary>
public sealed class UserPreferencesTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/me/preferences";

    [Fact] // US-10-20-AC1, FR-10-043, SPEC-10 §13 case 9, TS-10-098
    public async Task The_language_follows_the_organization_until_the_user_chooses_one()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var other = await pharmacy.UserAsync(SystemRoles.Cashier);
        var initial = await cashier.GetAsync(Url);
        initial["language"].ValueKind.Should().Be(JsonValueKind.Null);
        initial["theme"].GetString().Should().Be("System");
        initial["effectiveLanguage"].GetString().Should().Be("ar");

        const string Settings = "/api/v1/settings/organization";
        (await pharmacy.Owner.PatchAsync(Settings, new { values = new Dictionary<string, string> { ["DefaultLanguage"] = "en" } }, (await pharmacy.Owner.GetAsync(Settings)).ETag)).Status.Should().Be(200);
        (await cashier.GetAsync(Url))["effectiveLanguage"].GetString().Should().Be("en");

        var chosen = await cashier.PutAsync(Url, new { language = "ar", theme = "Dark" });
        chosen.Status.Should().Be(200);
        var anotherDevice = await pharmacy.SignInAsync(cashier.Id, cashier.Email);
        var loaded = await anotherDevice.GetAsync(Url);
        loaded.Text.Should().Be(chosen.Text);
        loaded["effectiveLanguage"].GetString().Should().Be("ar");
        loaded["theme"].GetString().Should().Be("Dark");
        (await other.GetAsync(Url))["theme"].GetString().Should().Be("System", "preferences belong to one user (BR-10-025)");

        (await cashier.PutAsync(Url, new { language = (string?)null, theme = "Light" }))["effectiveLanguage"].GetString().Should().Be("en");
    }

    [Fact] // US-10-20-AC2, US-10-21-AC2 (language), US-10-23-AC2 (theme), TS-10-099
    public async Task Unsupported_values_are_refused_and_nothing_changes()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Pharmacist);

        var response = await user.PutAsync(Url, new { language = "fr", theme = "Blue" });

        response.Status.Should().Be(400);
        response["errors"].GetProperty("language")[0].GetString().Should().Be("SETTINGS.UNSUPPORTED_LANGUAGE");
        response["errors"].GetProperty("theme")[0].GetString().Should().Be("SETTINGS.INVALID_THEME");
        (await user.GetAsync(Url))["theme"].GetString().Should().Be("System");
    }

    [Fact] // US-10-20-AC3, US-10-21-AC3, US-10-23-AC3: they belong to the user, so 401 is the only refusal, TS-10-100
    public async Task Preferences_need_a_signed_in_user()
    {
        using var client = pharmacy.Client();
        ((int)(await client.GetAsync(new Uri(Url, UriKind.Relative))).StatusCode).Should().Be(401);
    }
}
