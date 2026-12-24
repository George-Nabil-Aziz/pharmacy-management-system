using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>Protection of the refresh cookie, limits, notices and clean-up around the sign-in.</summary>
public sealed class SignInSecurityTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Refresh = "/api/v1/auth/refresh";
    private const string Logout = "/api/v1/auth/logout";

    /// <summary>A request without the headers that the test client adds by itself.</summary>
    private async Task<ApiResponse> PostAsync(string url, string? cookie, string? requestedWith = "XMLHttpRequest", string? origin = "http://localhost", string? referer = null, string? ip = null)
    {
        using var client = pharmacy.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        if (requestedWith is not null) request.Headers.Add("X-Requested-With", requestedWith);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (referer is not null) request.Headers.Add("Referer", referer);
        request.Headers.Add("X-Test-Remote-Ip", ip ?? $"10.{Random.Shared.Next(1, 250)}.{Random.Shared.Next(1, 250)}.7");
        using var response = await client.SendAsync(request);
        return await TestUser.ReadAsync(response);
    }

    private async Task<(TestUser User, string Cookie)> SignInAsync(TestUser? user = null)
    {
        user ??= await pharmacy.UserAsync(SystemRoles.Cashier);
        using var client = pharmacy.Client();
        using var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = TestPharmacy.Password });
        var body = await TestUser.ReadAsync(response);
        return (user with { Token = body["accessToken"].GetString()! }, CookieOf(response));
    }

    private static string CookieOf(HttpResponseMessage response) => response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];

    [Theory] // US-01-03 validation rules, ADR-005 §4.4
    [InlineData(Refresh)]
    [InlineData(Logout)]
    public async Task The_cookie_endpoints_refuse_requests_that_another_site_could_send(string url)
    {
        var (user, cookie) = await SignInAsync();

        var noHeader = await PostAsync(url, cookie, requestedWith: null);
        noHeader.Status.Should().Be(400);
        noHeader.Code.Should().Be("COMMON.VALIDATION_FAILED");
        foreach (var origin in new[] { "https://evil.example", "http://localhost.evil.example", "http://localhost:81", "null", null })
        {
            var foreign = await PostAsync(url, cookie, origin: origin);
            foreign.Status.Should().Be(403, $"the origin is {origin ?? "missing"}");
            foreign.Code.Should().Be("IDENTITY.ORIGIN_NOT_ALLOWED");
        }

        (await PostAsync(url, cookie, origin: null, referer: "https://evil.example/http://localhost/")).Status.Should().Be(403);
        (await PostAsync(url, cookie, origin: "https://evil.example", referer: "http://localhost/")).Status.Should().Be(403, "the origin counts when both are sent");

        (await user.GetAsync("/api/v1/auth/me")).Status.Should().Be(200, "nothing touched the session");
        (await PostAsync(url, cookie, origin: null, referer: "http://localhost/login")).Status.Should().BeOneOf(200, 204);
    }

    [Fact] // the web application may have another address than the API sees, for example behind a web server
    public async Task The_configured_public_address_is_an_allowed_origin()
    {
        await using var factory = pharmacy.Factory.WithWebHostBuilder(b => b.UseSetting("App:PublicUrl", "https://pharmacy.example.eg/"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        async Task<int> StatusAsync(string origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Logout);
            request.Headers.Add("X-Requested-With", "XMLHttpRequest");
            request.Headers.Add("Origin", origin);
            using var response = await client.SendAsync(request);
            return (int)response.StatusCode;
        }

        (await StatusAsync("https://pharmacy.example.eg")).Should().Be(204);
        (await StatusAsync("http://pharmacy.example.eg")).Should().Be(403);
    }

    [Fact] // API-DESIGN §10
    public async Task Refreshing_is_limited_to_30_a_minute_per_address()
    {
        for (var i = 0; i < 30; i++)
        {
            (await PostAsync(Refresh, null, ip: "10.8.8.8")).Status.Should().Be(401);
        }

        (await PostAsync(Refresh, null, ip: "10.8.8.8")).Code.Should().Be("COMMON.RATE_LIMITED");
        (await PostAsync(Refresh, null, ip: "10.8.8.9")).Status.Should().Be(401);
    }

    [Fact] // API-DESIGN §10: 300 requests a minute per user, whatever the endpoint
    public async Task A_user_has_a_general_limit_that_does_not_touch_others()
    {
        await using var factory = pharmacy.Factory.WithWebHostBuilder(b => b.UseSetting("RateLimits:RequestsPerUserPerMinute", "300"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        async Task<HttpResponseMessage> LoginAsync(TestUser user)
            => await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = TestPharmacy.Password });
        async Task<string> TokenAsync(TestUser user) => (await TestUser.ReadAsync(await LoginAsync(user)))["accessToken"].GetString()!;
        async Task<(int Status, bool RetryAfter)> GetAsync(string token, string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new("Bearer", token);
            using var response = await client.SendAsync(request);
            return ((int)response.StatusCode, response.Headers.RetryAfter is not null);
        }

        // Another factory has another signing key, so both users sign in there.
        var (busy, other) = (await TokenAsync(await pharmacy.UserAsync(SystemRoles.Cashier)), await TokenAsync(await pharmacy.UserAsync(SystemRoles.Cashier)));
        var statuses = new List<int>();
        await Parallel.ForEachAsync(Enumerable.Range(0, 300), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, _) =>
        {
            var (status, _) = await GetAsync(busy, i % 2 == 0 ? "/api/v1/auth/me" : "/api/v1/me/preferences");
            lock (statuses) statuses.Add(status);
        });

        statuses.Should().OnlyContain(s => s == 200);
        (await GetAsync(busy, "/api/v1/auth/me")).Should().Be((429, true));
        (await GetAsync(other, "/api/v1/auth/me")).Status.Should().Be(200);
    }

    [Fact] // US-01-03-AC2, SPEC-01 §17
    public async Task A_reused_refresh_token_sends_one_notice_to_the_user()
    {
        var (user, cookie) = await SignInAsync();
        (await PostAsync(Refresh, cookie)).Status.Should().Be(200);

        (await PostAsync(Refresh, cookie)).Code.Should().Be("IDENTITY.REFRESH_TOKEN_REUSED");
        (await PostAsync(Refresh, cookie)).Code.Should().Be("IDENTITY.REFRESH_TOKEN_INVALID");

        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.emails WHERE recipient = @r", ("r", user.Email))).Should().Be(1);
        (await pharmacy.LastEmailAsync(user.Email)).Should().Contain("جلساتك").And.NotContain(cookie.Split('=')[1]);
    }

    [Fact] // US-01-02-AC1
    public async Task The_time_of_the_last_sign_in_is_kept_on_the_user()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var before = DateTime.UtcNow;
        await pharmacy.LoginAsync(user.Email, "Wrong-Pass-123");
        (await pharmacy.ScalarAsync<bool>("SELECT last_login_at IS NULL FROM identity.users WHERE id = @u", ("u", user.Id))).Should().BeTrue("a failed attempt does not count");

        await SignInAsync(user);

        (await pharmacy.ScalarAsync<DateTime>("SELECT last_login_at FROM identity.users WHERE id = @u", ("u", user.Id))).Should().BeOnOrAfter(before.AddSeconds(-1));
    }

    [Fact] // US-01-02-AC3, FR-01-005
    public async Task Me_describes_the_user_with_the_organization_and_every_branch()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Pharmacist, branches: [pharmacy.BranchId, pharmacy.OtherBranchId]);

        var me = await user.GetAsync("/api/v1/auth/me");

        me["userId"].GetGuid().Should().Be(user.Id);
        me["organizationId"].GetGuid().Should().Be(pharmacy.OrganizationId);
        me["organizationName"].GetString().Should().Be("صيدلية النور");
        me["roles"].EnumerateArray().Select(r => r.GetString()).Should().Equal(SystemRoles.Pharmacist);
        me["permissions"].EnumerateArray().Select(p => p.GetString()).Should().BeEquivalentTo(SystemRoles.PermissionsOf(SystemRoles.Pharmacist));
        me["branches"].EnumerateArray().ToDictionary(b => b.GetProperty("code").GetString()!, b => b.GetProperty("isDefault").GetBoolean())
            .Should().BeEquivalentTo(new Dictionary<string, bool> { ["CAI01"] = true, ["ALX02"] = false });
        me["allBranches"].GetBoolean().Should().BeFalse();
        me["mustChangePassword"].GetBoolean().Should().BeFalse();
        me["mfaEnabled"].GetBoolean().Should().BeFalse();
        me["restriction"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
    }

    [Fact] // FR-01-012, US-01-02 edge case
    public async Task A_weaker_hash_is_renewed_at_sign_in_and_the_password_stays_the_same()
    {
        var user = await pharmacy.UserAsync(SystemRoles.Cashier);
        var weak = new PasswordHasher<object>(Options.Create(new PasswordHasherOptions { IterationCount = 10_000 })).HashPassword(new object(), TestPharmacy.Password);
        await pharmacy.ExecuteAsync("UPDATE identity.users SET password_hash = @h WHERE id = @u", ("h", weak), ("u", user.Id));
        Task<string> HashAsync() => pharmacy.ScalarAsync<string>("SELECT password_hash FROM identity.users WHERE id = @u", ("u", user.Id));

        await pharmacy.LoginAsync(user.Email, "Wrong-Pass-123");
        (await HashAsync()).Should().Be(weak);
        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(200);

        var renewed = await HashAsync();
        renewed.Should().NotBe(weak);
        (await pharmacy.LoginAsync(user.Email)).Status.Should().Be(200);
        (await HashAsync()).Should().Be(renewed, "a current hash is left alone");
    }

    [Fact] // NFR-01-013
    public async Task The_clean_up_removes_old_attempts_and_ended_refresh_tokens_only()
    {
        var (old, _) = await SignInAsync();
        var (recent, recentCookie) = await SignInAsync();
        async Task AgeAsync(Guid user, int days, int attemptDays)
        {
            await pharmacy.ExecuteAsync("UPDATE identity.sessions SET created_at = now() - @d * interval '1 day' WHERE user_id = @u", ("d", days), ("u", user));
            await pharmacy.ExecuteAsync("UPDATE identity.login_attempts SET occurred_at = now() - @d * interval '1 day' WHERE user_id = @u", ("d", attemptDays), ("u", user));
        }

        await AgeAsync(old.Id, 61, 181);
        await AgeAsync(recent.Id, 29, 179);
        Task<long> CountAsync(string sql, Guid user) => pharmacy.ScalarAsync<long>(sql, ("u", user));
        const string Attempts = "SELECT count(*) FROM identity.login_attempts WHERE user_id = @u";
        const string Tokens = "SELECT count(*) FROM identity.refresh_tokens t JOIN identity.sessions s ON s.id = t.session_id WHERE s.user_id = @u";

        var job = pharmacy.Factory.Services.GetServices<IBackgroundJob>().Single(j => j.Name == "identity.sign-in-cleanup");
        await job.RunAsync(CancellationToken.None);
        await job.RunAsync(CancellationToken.None);

        (await CountAsync(Attempts, old.Id)).Should().Be(0);
        (await CountAsync(Tokens, old.Id)).Should().Be(0);
        (await CountAsync(Attempts, recent.Id)).Should().Be(1);
        (await PostAsync(Refresh, recentCookie)).Status.Should().Be(200, "a session that can still be renewed keeps its token");
    }
}
