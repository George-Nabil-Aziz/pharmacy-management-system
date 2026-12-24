using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Pharmacy.IntegrationTests;

public sealed class UnhandledExceptionTests(TestingFactory factory) : IClassFixture<TestingFactory>
{
    [Theory] // API-DESIGN §5: the id that support asks for is the one in the logs and in the audit log
    [InlineData("/test/throw")]
    [InlineData("/api/v1/auth/me")]
    [InlineData("/no/such/route")]
    public async Task The_trace_id_of_a_problem_is_the_correlation_id(string url)
    {
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Correlation-Id", "abc-123");

        using var json = JsonDocument.Parse(await (await client.GetAsync(new Uri(url, UriKind.Relative))).Content.ReadAsStringAsync());

        json.RootElement.GetProperty("traceId").GetString().Should().Be("abc-123");
    }

    [Fact]
    public async Task Unhandled_exception_returns_500_problem_details_without_stack_trace()
    {
        var testing = factory;
        using var client = testing.CreateClient();

        var response = await client.GetAsync(new Uri("/test/throw", UriKind.Relative));
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("status").GetInt32().Should().Be(500);
        json.RootElement.GetProperty("code").GetString().Should().Be("COMMON.INTERNAL_ERROR");
        body.Should().NotContain("at Program").And.NotContain("InvalidOperationException").And.NotContain("secret-internal-detail");
    }
}
