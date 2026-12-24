using System.Net.Http.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

public sealed class LogoutTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private async Task<(TestUser User, string Cookie)> SignInWithCookieAsync(TestUser user)
    {
        using var client = pharmacy.Client();
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = TestPharmacy.Password });
        var body = await TestUser.ReadAsync(response);
        return (user with { Token = body["accessToken"].GetString()! }, response.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
    }

    private async Task<(int Status, string? SetCookie)> PostWithCookieAsync(string url, string? cookie)
    {
        using var client = pharmacy.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        using var response = await client.SendAsync(request);
        return ((int)response.StatusCode, response.Headers.TryGetValues("Set-Cookie", out var values) ? values.Single() : null);
    }

    [Fact] // US-01-04-AC1, AC2, TS-01-018, TS-01-019
    public async Task Logout_by_token_or_cookie_ends_only_that_session_and_can_be_repeated()
    {
        var other = await pharmacy.UserAsync(SystemRoles.Cashier);
        var (byToken, tokenCookie) = await SignInWithCookieAsync(other);
        var (byCookie, cookie) = await SignInWithCookieAsync(other);

        (await byToken.PostAsync("/api/v1/auth/logout")).Status.Should().Be(204);
        (await byToken.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        (await PostWithCookieAsync("/api/v1/auth/refresh", tokenCookie)).Status.Should().Be(401);
        (await byToken.PostAsync("/api/v1/auth/logout")).Status.Should().Be(204);

        var logout = await PostWithCookieAsync("/api/v1/auth/logout", cookie);
        logout.Status.Should().Be(204);
        logout.SetCookie.Should().StartWith("pms_refresh=;");
        (await byCookie.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        (await PostWithCookieAsync("/api/v1/auth/logout", cookie)).Status.Should().Be(204);
        (await PostWithCookieAsync("/api/v1/auth/logout", null)).Status.Should().Be(204);

        (await other.GetAsync("/api/v1/auth/me")).Status.Should().Be(200, "the third session is untouched");
    }

    [Fact] // US-01-04-AC3, AC4, TS-01-020
    public async Task Logout_all_ends_every_session_and_needs_a_token()
    {
        var first = await pharmacy.UserAsync(SystemRoles.Cashier);
        var second = await pharmacy.SignInAsync(first.Id, first.Email);
        var (third, cookie) = await SignInWithCookieAsync(first);
        var stamp = await pharmacy.ScalarAsync<Guid>("SELECT security_stamp FROM identity.users WHERE id = @u", ("u", first.Id));

        (await PostWithCookieAsync("/api/v1/auth/logout-all", cookie)).Status.Should().Be(401);
        (await third.GetAsync("/api/v1/auth/me")).Status.Should().Be(200);

        (await third.PostAsync("/api/v1/auth/logout-all")).Status.Should().Be(204);
        foreach (var session in new[] { first, second, third })
        {
            (await session.GetAsync("/api/v1/auth/me")).Code.Should().Be("IDENTITY.SESSION_REVOKED");
        }

        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM identity.sessions WHERE user_id = @u AND revoke_reason = 'LogoutAll'", ("u", first.Id))).Should().Be(3);
        (await pharmacy.ScalarAsync<Guid>("SELECT security_stamp FROM identity.users WHERE id = @u", ("u", first.Id))).Should().NotBe(stamp);
        (await pharmacy.AuditCountAsync("IDENTITY.SESSION_REVOKED", first.Id)).Should().Be(1);
    }

    [Fact] // US-01-03-AC2, US-01-05-AC1: security events are audited
    public async Task Token_reuse_and_password_change_are_audited()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var (current, cookie) = await SignInWithCookieAsync(user);

        await current.PostAsync("/api/v1/auth/password/change", new { currentPassword = TestPharmacy.Password, newPassword = "Delta-Clinic-77" });
        await PostWithCookieAsync("/api/v1/auth/refresh", cookie);
        (await PostWithCookieAsync("/api/v1/auth/refresh", cookie)).Status.Should().Be(401);

        (await pharmacy.AuditCountAsync("IDENTITY.PASSWORD_CHANGED", user.Id)).Should().Be(1);
        (await pharmacy.AuditCountAsync("IDENTITY.REFRESH_TOKEN_REUSE_DETECTED", user.Id)).Should().Be(1);
    }
}
