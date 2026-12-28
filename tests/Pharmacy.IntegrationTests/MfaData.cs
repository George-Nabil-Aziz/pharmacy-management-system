using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>The authenticator application of a test user.</summary>
internal sealed class Authenticator(TestPharmacy pharmacy, string secret)
{
    private readonly byte[] _secret = Decode(secret);

    public IReadOnlyList<string> RecoveryCodes { get; set; } = [];

    /// <summary>The code of the present step, or of a step beside it: -1, 0 and 1 are accepted, each once and only in this order.</summary>
    public string Code(int offset = 0) => Totp.CodeOf(_secret, Totp.StepOf(pharmacy.Factory.Clock.GetUtcNow()) + offset);

    /// <summary>A code of six digits that is wrong for every accepted step.</summary>
    public string WrongCode() => Enumerable.Range(0, 10).Select(i => $"00000{i}").First(c => Enumerable.Range(-2, 5).All(o => Code(o) != c));

    private static byte[] Decode(string text)
    {
        var bits = string.Concat(text.Select(c => Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(c, StringComparison.Ordinal), 2).PadLeft(5, '0')));
        return [.. Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(i * 8, 8), 2))];
    }
}

internal static class MfaData
{
    public const string Enroll = "/api/v1/auth/mfa/totp/enroll";
    public const string Confirm = "/api/v1/auth/mfa/totp/confirm";

    /// <summary>Turns two-step sign-in on for the user, with the code of the step before the present one, so two more codes can be used at once.</summary>
    public static async Task<Authenticator> UseAuthenticatorAsync(this TestUser user)
    {
        var started = await user.PostAsync(Enroll, new { currentPassword = TestPharmacy.Password });
        started.Status.Should().Be(200, started.Text);
        var authenticator = new Authenticator(user.Pharmacy, started["secret"].GetString()!);
        var confirmed = await user.PostAsync(Confirm, new { code = authenticator.Code(-1) });
        confirmed.Status.Should().Be(200, confirmed.Text);
        authenticator.RecoveryCodes = [.. confirmed["codes"].EnumerateArray().Select(c => c.GetString()!)];
        return authenticator;
    }

    public static Task<ApiResponse> SecondStepAsync(this TestPharmacy pharmacy, string mfaToken, string code) => pharmacy.AnonymousAsync("/api/v1/auth/login/mfa", new { mfaToken, code });

    /// <summary>The token that a right password gives to a user with an authenticator.</summary>
    public static async Task<string> FirstStepAsync(this TestPharmacy pharmacy, TestUser user)
    {
        var first = await pharmacy.LoginAsync(user.Email);
        first.Status.Should().Be(200, first.Text);
        first["mfaRequired"].GetBoolean().Should().BeTrue();
        return first["mfaToken"].GetString()!;
    }
}
