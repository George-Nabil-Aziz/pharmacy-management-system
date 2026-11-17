using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Pharmacy.IntegrationTests;

public sealed class HealthTests(TestingFactory factory) : IClassFixture<TestingFactory>
{
    [Fact]
    public async Task Live_endpoint_returns_200()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
