using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

/// <summary>The real time, unless a test sets another one.</summary>
public sealed class TestClock : TimeProvider
{
    public DateTimeOffset? Now { get; set; }

    public override DateTimeOffset GetUtcNow() => Now ?? base.GetUtcNow();
}

/// <summary>Host wired to the fixture database (migrations already applied by the fixture).</summary>
public sealed class ApiFactory(PostgreSqlFixture db) : WebApplicationFactory<Program>
{
    /// <summary>The private folder for uploaded files of this host.</summary>
    public string FilesPath { get; } = Path.Combine(Path.GetTempPath(), "pms-files-" + Guid.NewGuid().ToString("N"));

    /// <summary>The clock of this host, for tests that need another day.</summary>
    public TestClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", db.ConnectionString);
        builder.UseSetting("Files:RootPath", FilesPath);
        builder.UseSetting("Serilog:MinimumLevel", "Warning"); // writing a line per request slows the suite down
        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (Directory.Exists(FilesPath))
        {
            Directory.Delete(FilesPath, recursive: true);
        }
    }
}

public sealed class AuthEndpointsTests : IClassFixture<PostgreSqlFixture>, IDisposable
{
    private const string Password = "Nile-Pharma-2026";
    private readonly PostgreSqlFixture _db;
    private readonly ApiFactory _factory;

    public AuthEndpointsTests(PostgreSqlFixture db)
    {
        _db = db;
        _factory = new ApiFactory(db);
    }

    public void Dispose() => _factory.Dispose();

    private HttpClient Client() => _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    private async Task<string> NewUserAsync()
    {
        var email = $"user{Guid.NewGuid():N}@example.eg";
        await new UserStore(_db.ConnectionString, TimeProvider.System).CreateActiveUserAsync(Guid.CreateVersion7(), email, "Mona Adel", Password);
        return email;
    }

    private static HttpRequestMessage Post(string url, object? body = null, string? cookie = null, string? bearer = null, string? ip = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = body is null ? null : JsonContent.Create(body) };
        if (cookie is not null) request.Headers.Add("Cookie", cookie);
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        if (ip is not null) request.Headers.Add("X-Test-Remote-Ip", ip);
        return request;
    }

    private static string RefreshCookieOf(HttpResponseMessage response)
    {
        var header = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("pms_refresh=", StringComparison.Ordinal));
        return header.Split(';')[0];
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString();

    [Fact] // US-01-02-AC1 + ADR-005 cookie rules
    public async Task Login_returns_an_access_token_and_sets_a_strict_http_only_refresh_cookie()
    {
        var email = await NewUserAsync();
        using var client = Client();

        var response = await client.SendAsync(Post("/api/v1/auth/login", new { email, password = Password }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("accessToken").GetString().Should().NotBeNullOrEmpty();
        body.GetProperty("expiresIn").GetInt32().Should().Be(900);
        body.GetProperty("mfaRequired").GetBoolean().Should().BeFalse();
        body.TryGetProperty("refreshToken", out _).Should().BeFalse("the refresh token travels only in the cookie");

        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("pms_refresh=", StringComparison.Ordinal)).ToLowerInvariant();
        cookie.Should().Contain("httponly").And.Contain("secure").And.Contain("samesite=strict").And.Contain("path=/api/v1/auth");
    }

    [Fact] // US-01-02-AC3 / AC4
    public async Task Me_requires_a_valid_access_token()
    {
        var email = await NewUserAsync();
        using var client = Client();
        var login = await (await client.SendAsync(Post("/api/v1/auth/login", new { email, password = Password }))).Content.ReadFromJsonAsync<JsonElement>();

        using var withToken = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        withToken.Headers.Authorization = new("Bearer", login.GetProperty("accessToken").GetString());
        var me = await client.SendAsync(withToken);
        me.StatusCode.Should().Be(HttpStatusCode.OK);
        var principal = await me.Content.ReadFromJsonAsync<JsonElement>();
        principal.GetProperty("email").GetString().Should().Be(email);
        principal.GetProperty("fullName").GetString().Should().Be("Mona Adel");

        var anonymous = await client.GetAsync(new Uri("/api/v1/auth/me", UriKind.Relative));
        anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CodeOf(anonymous)).Should().Be("IDENTITY.UNAUTHENTICATED");
        anonymous.Headers.WwwAuthenticate.ToString().Should().StartWith("Bearer");
    }

    [Fact] // US-01-03-AC1, AC2 over HTTP (CS-12)
    public async Task Refresh_rotates_the_cookie_and_a_reused_cookie_is_rejected_and_cleared()
    {
        var email = await NewUserAsync();
        using var client = Client();
        var first = RefreshCookieOf(await client.SendAsync(Post("/api/v1/auth/login", new { email, password = Password })));

        var refreshed = await client.SendAsync(Post("/api/v1/auth/refresh", cookie: first));
        refreshed.StatusCode.Should().Be(HttpStatusCode.OK);
        var second = RefreshCookieOf(refreshed);
        second.Should().NotBe(first);

        var reused = await client.SendAsync(Post("/api/v1/auth/refresh", cookie: first));
        reused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CodeOf(reused)).Should().Be("IDENTITY.REFRESH_TOKEN_REUSED");
        reused.Headers.GetValues("Set-Cookie").Single().Should().StartWith("pms_refresh=;");
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        var email = await NewUserAsync();
        using var client = Client();
        var login = await client.SendAsync(Post("/api/v1/auth/login", new { email, password = Password }));
        var cookie = RefreshCookieOf(login);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();

        (await client.SendAsync(Post("/api/v1/auth/logout", bearer: token))).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await client.SendAsync(Post("/api/v1/auth/refresh", cookie: cookie))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact] // US-01-02-AC2, US-01-07-AC1 over HTTP
    public async Task Wrong_password_is_401_and_the_fifth_failure_is_423()
    {
        var email = await NewUserAsync();
        using var client = Client();
        for (var i = 0; i < 4; i++)
        {
            var failed = await client.SendAsync(Post("/api/v1/auth/login", new { email, password = "Wrong-Pass-123" }, ip: "10.1.0.1"));
            failed.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await CodeOf(failed)).Should().Be("IDENTITY.INVALID_CREDENTIALS");
        }

        var locked = await client.SendAsync(Post("/api/v1/auth/login", new { email, password = "Wrong-Pass-123" }, ip: "10.1.0.1"));
        locked.StatusCode.Should().Be((HttpStatusCode)423);
        var problem = await locked.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("code").GetString().Should().Be("IDENTITY.ACCOUNT_LOCKED");
        problem.GetProperty("retryAfterSeconds").GetInt32().Should().Be(900);
    }

    [Fact] // US-01-07-AC8: 31st attempt from one IP within a minute
    public async Task Login_is_rate_limited_per_ip()
    {
        using var client = Client();
        for (var i = 0; i < 30; i++)
        {
            var attempt = await client.SendAsync(Post("/api/v1/auth/login", new { email = $"nobody{i}@example.eg", password = "x" }, ip: "10.9.9.9"));
            attempt.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, $"attempt {i + 1} is within the limit");
        }

        var limited = await client.SendAsync(Post("/api/v1/auth/login", new { email = "nobody31@example.eg", password = "x" }, ip: "10.9.9.9"));

        limited.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await CodeOf(limited)).Should().Be("COMMON.RATE_LIMITED");
        limited.Headers.RetryAfter.Should().NotBeNull();
    }

    [Fact] // US-01-05-AC1 / AC5 over HTTP
    public async Task Change_password_requires_authentication_and_returns_204()
    {
        var email = await NewUserAsync();
        using var client = Client();

        (await client.SendAsync(Post("/api/v1/auth/password/change", new { currentPassword = Password, newPassword = "Delta-Clinic-77" })))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var token = (await (await client.SendAsync(Post("/api/v1/auth/login", new { email, password = Password }))).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken").GetString();
        var changed = await client.SendAsync(Post("/api/v1/auth/password/change", new { currentPassword = Password, newPassword = "Delta-Clinic-77" }, bearer: token));

        changed.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Malformed_login_body_is_a_validation_error()
    {
        using var client = Client();

        var response = await client.SendAsync(Post("/api/v1/auth/login", new { email = "" }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOf(response)).Should().Be("COMMON.VALIDATION_FAILED");
    }
}
