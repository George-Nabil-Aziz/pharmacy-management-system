using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.IntegrationTests;

/// <summary>US-02-01: the organization comes from the signed-in user only, on every table, query and endpoint. Checks with a second organization are deferred (D-01, D-03).</summary>
public sealed partial class TenancyTests(TestPharmacy pharmacy, TestingFactory withoutDatabase) : IClassFixture<TestPharmacy>, IClassFixture<TestingFactory>
{
    [Fact] // US-02-01-AC1
    public async Task An_organization_id_in_the_request_is_ignored()
    {
        var other = Guid.CreateVersion7();
        await pharmacy.ExecuteAsync("INSERT INTO org.organizations (id, name, created_at) VALUES (@id, 'Another pharmacy', now())", ("id", other));
        using var client = pharmacy.Client();
        foreach (var url in new[] { "/api/v1/organization", "/api/v1/branches", "/api/v1/users" })
        {
            var expected = await pharmacy.Owner.GetAsync(url);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{url}?organizationId={other}&organization_id={other}");
            request.Headers.Authorization = new("Bearer", pharmacy.Owner.Token);
            request.Headers.Add("X-Organization-Id", other.ToString());

            var answer = await TestUser.ReadAsync(await client.SendAsync(request));

            answer.Status.Should().Be(200, url);
            answer.Text.Should().Be(expected.Text, url).And.NotContain("Another pharmacy");
        }

        (await pharmacy.Owner.GetAsync("/api/v1/organization"))["nameAr"].GetString().Should().Be("صيدلية النور");
    }

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex RouteParameter();

    [Fact] // US-02-01-AC2: this host has no database at all, so the answer proves that nothing was read
    public async Task Without_a_token_every_endpoint_answers_401_before_it_reads_any_data()
    {
        using var client = withoutDatabase.CreateClient();
        var endpoints = withoutDatabase.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null).ToList();

        endpoints.Should().HaveCountGreaterThan(100);
        foreach (var endpoint in endpoints)
        {
            var method = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods[0] ?? "GET";
            var url = "/" + RouteParameter().Replace(endpoint.RoutePattern.RawText!.TrimStart('/'), Guid.NewGuid().ToString());
            using var request = new HttpRequestMessage(new HttpMethod(method), url);

            using var response = await client.SendAsync(request);

            ((int)response.StatusCode).Should().Be(401, $"{method} {url}");
            (await TestUser.ReadAsync(response)).Code.Should().Be("IDENTITY.UNAUTHENTICATED");
        }
    }

    [Fact] // US-02-01-AC8 for the schema: a new table without the organization fails here
    public async Task Every_business_table_belongs_to_an_organization()
    {
        await using var s = await new Db(pharmacy.ConnectionString).OpenAsync();
        var without = await s.QueryAsync("""
            SELECT t.table_schema || '.' || t.table_name FROM information_schema.tables t
            WHERE t.table_type = 'BASE TABLE' AND t.table_schema NOT IN ('public', 'pg_catalog', 'information_schema') AND NOT EXISTS (
                SELECT 1 FROM information_schema.columns c WHERE c.table_schema = t.table_schema AND c.table_name = t.table_name AND c.column_name = 'organization_id' AND c.is_nullable = 'NO')
            """, r => r.GetString(0));

        without.Should().BeEquivalentTo(
        [
            "org.organizations", // the organization itself
            "platform.job_runs", // the jobs of the server
            "identity.login_attempts", "identity.login_locks", // before the sign-in there is only an e-mail address
            "identity.refresh_tokens", "identity.password_history", // parts of a session and of a user
        ]);
    }

    [GeneratedRegex(@"\b(?:FROM|JOIN|UPDATE|INTO)\s+(?:org(?!\.organizations)|catalog|inventory|procurement|patients|prescriptions|sales|platform)\.\w+")]
    private static partial Regex BusinessTable();

    // Files with SQL that needs no organization, or gets the condition from the class that uses them.
    private static readonly string[] Exceptions =
    [
        "MedicineListItem.cs", // columns and joins of MedicineList and MedicineSearch
        "NotificationPurgeJob.cs", // deletes by age, for all
    ];

    [Fact] // US-02-01-AC8 for plain SQL: names the file whose queries do not mention the organization. Users are found by their own unique id or e-mail.
    public void Every_file_with_queries_on_business_data_filters_on_the_organization()
    {
        var modules = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src", "Modules"));
        var files = Directory.EnumerateFiles(modules, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).Where(f => BusinessTable().IsMatch(f.Text)).ToList();

        files.Should().HaveCountGreaterThan(40);
        files.Where(f => !f.Text.Contains("organization_id", StringComparison.Ordinal)).Select(f => f.Name).Except(Exceptions).Should().BeEmpty();
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
