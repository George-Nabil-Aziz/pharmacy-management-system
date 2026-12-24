using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Pharmacy.IntegrationTests;

/// <summary>SECURITY-ARCHITECTURE §10.1: browser headers of the API.</summary>
public sealed class SecurityHeadersTests(TestingFactory factory) : IClassFixture<TestingFactory>
{
    [Theory] // success, refusal, unknown route and unhandled exception alike
    [InlineData("/health/live", 200)]
    [InlineData("/api/v1/auth/me", 401)]
    [InlineData("/no/such/route", 404)]
    [InlineData("/test/throw", 500)]
    public async Task Every_answer_has_the_security_headers(string url, int status)
    {
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        using var response = await client.GetAsync(new Uri(url, UriKind.Relative));

        ((int)response.StatusCode).Should().Be(status);
        string? Header(string name) => response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null;
        Header("Content-Security-Policy").Should().Be("default-src 'none'; frame-ancestors 'none'");
        Header("X-Content-Type-Options").Should().Be("nosniff");
        Header("X-Frame-Options").Should().Be("DENY");
        Header("Referrer-Policy").Should().Be("no-referrer");
        Header("Cross-Origin-Resource-Policy").Should().Be("same-origin");
        Header("Cross-Origin-Opener-Policy").Should().Be("same-origin");
        Header("Cache-Control").Should().Contain("no-store");
        Header("Strict-Transport-Security").Should().Be("max-age=31536000; includeSubDomains");
        Header("Server").Should().BeNull();
    }

    [Fact] // a browser ignores the header over http, and a development machine must not get it
    public async Task Strict_transport_security_is_sent_over_https_only()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative));

        response.Headers.Contains("Strict-Transport-Security").Should().BeFalse();
    }
}
