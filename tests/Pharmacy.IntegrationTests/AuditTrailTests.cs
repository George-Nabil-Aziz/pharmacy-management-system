using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-01 and US-10-02: what an audit entry contains, what happens when it cannot be written, and that nothing escapes it.</summary>
public sealed partial class AuditTrailTests(TestPharmacy pharmacy) : ReceiptTest(pharmacy)
{
    private const string Logs = "/api/v1/audit/logs";

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, params (string Name, string Value)[] headers)
    {
        using var client = Pharmacy.Client();
        using var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new("Bearer", Pharmacy.Owner.Token);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return await client.SendAsync(request);
    }

    [Fact] // US-10-01-AC1, US-10-01-AC3, TS-10-001, TS-10-003
    public async Task An_entry_says_who_did_what_where_and_from_which_device()
    {
        var url = $"/api/v1/branches/{Pharmacy.BranchId}/settings";
        var etag = (await Pharmacy.Owner.GetAsync(url)).ETag!;
        var agent = "Mozilla/5.0 " + new string('x', 700);
        var before = DateTimeOffset.UtcNow;

        using var response = await SendAsync(HttpMethod.Patch, url, new { values = new Dictionary<string, object> { ["CashVarianceTolerance"] = "7.00" } },
            ("If-Match", etag), ("User-Agent", agent), ("X-Test-Remote-Ip", "197.32.10.5"), ("X-Correlation-Id", "trace-of-this-request"));
        ((int)response.StatusCode).Should().Be(200, await response.Content.ReadAsStringAsync());

        var today = DateTime.UtcNow;
        var found = await Pharmacy.Owner.GetAsync($"{Logs}?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}&correlationId=trace-of-this-request");
        var entry = found["items"].EnumerateArray().Should().ContainSingle("one change, one entry").Subject;
        entry.GetProperty("eventCode").GetString().Should().Be("SETTINGS.BRANCH_SETTING_CHANGED");
        entry.GetProperty("category").GetString().Should().Be("Configuration");
        entry.GetProperty("outcome").GetString().Should().Be("Succeeded");
        entry.GetProperty("branchId").GetGuid().Should().Be(Pharmacy.BranchId);
        entry.GetProperty("actorType").GetString().Should().Be("User");
        entry.GetProperty("actorUserId").GetGuid().Should().Be(Pharmacy.OwnerId);
        entry.GetProperty("entityId").GetGuid().Should().Be(Pharmacy.BranchId);
        var at = entry.GetProperty("occurredAt").GetDateTimeOffset();
        at.Should().BeCloseTo(before, TimeSpan.FromSeconds(30));
        at.Offset.Should().Be(TimeSpan.Zero);

        var detail = await Pharmacy.Owner.GetAsync($"{Logs}/{entry.GetProperty("id").GetGuid()}");
        detail["ipAddress"].GetString().Should().Be("197.32.10.5");
        detail["userAgent"].GetString().Should().Be(agent[..512]);
    }

    [Fact] // FR-10-002, FR-10-012: jobs have no user, no address and no browser
    public async Task Entries_of_the_system_are_told_from_those_of_users()
    {
        var entity = Guid.NewGuid();
        await Pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(Pharmacy.OrganizationId, Pharmacy.BranchId, null, "INVENTORY.RECONCILIATION_DRIFT_DETECTED", "Branch", entity, null, "{}", "job"));
            return Result.Success();
        });
        var today = DateTime.UtcNow;
        var url = $"{Logs}?from={today.AddDays(-1):yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}&limit=200&actorType=";

        var system = (await Pharmacy.Owner.GetAsync(url + "System"))["items"].EnumerateArray().Single(i => i.GetProperty("entityId").GetGuid() == entity); // other tests here run the jobs
        system.GetProperty("actorUserId").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await Pharmacy.Owner.GetAsync($"{Logs}/{system.GetProperty("id").GetGuid()}"))["ipAddress"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await Pharmacy.Owner.GetAsync(url + "User"))["items"].EnumerateArray().Should().NotBeEmpty().And.OnlyContain(i => i.GetProperty("actorType").GetString() == "User");
        (await Pharmacy.Owner.GetAsync(url + "Robot")).Code.Should().Be("COMMON.VALIDATION_FAILED");
    }

    [Fact] // US-10-01-AC4
    public async Task An_update_records_the_changed_fields_only_and_never_a_secret()
    {
        var user = await Pharmacy.UserAsync("CASHIER");
        var url = $"/api/v1/users/{user.Id}";
        var current = await Pharmacy.Owner.GetAsync(url);
        Ok(await Pharmacy.Owner.PatchAsync(url, new { fullName = "Hala Samir" }, current.ETag));
        Ok(await Pharmacy.Owner.PostAsync($"{url}/password-reset", new { mode = "temporaryPassword" }));

        (await Pharmacy.ScalarAsync<string>("SELECT before_json::text || after_json::text FROM platform.audit_logs WHERE action = 'IDENTITY.USER_UPDATED' AND entity_id = @u", ("u", user.Id)))
            .Should().Be("""{"fullName": "Test CASHIER"}{"fullName": "Hala Samir"}""");
        var hash = await Pharmacy.ScalarAsync<string>("SELECT password_hash FROM identity.users WHERE id = @u", ("u", user.Id));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE strpos(coalesce(before_json::text, '') || coalesce(after_json::text, ''), @h) > 0", ("h", hash))).Should().Be(0);
    }

    [Fact] // US-10-01-AC7 (failed sign-in), SPEC-01 §8.3
    public async Task A_failed_sign_in_is_kept_in_the_login_history_and_not_in_the_audit_log()
    {
        var user = await Pharmacy.UserAsync("CASHIER");

        (await Pharmacy.LoginAsync(user.Email, "Wrong-Pass-123")).Status.Should().Be(401);

        (await Pharmacy.ScalarAsync<string>("SELECT outcome || ' ' || failure_code FROM identity.login_attempts WHERE user_id = @u", ("u", user.Id))).Should().Be("Failed IDENTITY.INVALID_CREDENTIALS");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE entity_id = @u OR actor_user_id = @u", ("u", user.Id))).Should().Be(0);
    }

    [Fact] // US-10-01-AC2, TS-10-002: with a goods receipt as the stock document
    public async Task Without_an_audit_entry_nothing_is_changed()
    {
        var receipt = await DraftAsync(Line(await MedicineAsync()));
        var before = await Pharmacy.SnapshotAsync();

        await Pharmacy.DuringAsync("platform.audit_logs", Faults.Error, async () =>
        {
            var refused = await Keeper.PostAsync($"{Receipts}/{receipt.Id}/post", key: Guid.NewGuid().ToString());
            refused.Status.Should().Be(500);
            refused.Code.Should().Be("AUDIT.WRITE_FAILED");
            refused.Text.Should().NotContain("injected fault");
        });

        (await Pharmacy.SnapshotAsync()).Should().BeEquivalentTo(before);
        (await ReadAsync(receipt.Id))["status"].GetString().Should().Be("Draft");
    }

    [Theory] // US-10-02-AC1, TS-10-008
    [InlineData("ar", "تغيير سعر")]
    [InlineData("en", "Price changed")]
    public async Task The_catalog_has_a_name_for_every_event_in_the_language_of_the_request(string language, string price)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/audit/event-types", null, ("Accept-Language", language));
        var events = (await TestUser.ReadAsync(response)).Body.EnumerateArray().ToDictionary(e => e.GetProperty("code").GetString()!);

        events.Keys.Should().BeEquivalentTo(AuditEvents.All.Keys);
        events.Should().OnlyContain(e => e.Value.GetProperty("name").GetString() != e.Key, "a code without a text shows the code");
        var changed = events["CATALOG.PRICE_CHANGED"];
        changed.GetProperty("name").GetString().Should().Be(price);
        changed.GetProperty("ownerSpec").GetString().Should().Be("SPEC-03");
        changed.GetProperty("retentionClass").GetString().Should().Be("FIN");
        events["PATIENTS.MEDICAL_DATA_READ"].GetProperty("retentionClass").GetString().Should().Be("PHI");
    }

    [GeneratedRegex("\"(?<code>[A-Z]+\\.[A-Z_]+)\"")]
    private static partial Regex Code();

    private static string Root => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", ".."));

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static IEnumerable<(string Name, string Text)> Sources(string folder) => Directory.EnumerateFiles(Path.Combine(Root, folder), "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    [Fact] // US-10-02-AC3, TS-10-010: fails with the names of the events that the application writes and no test looks for
    public void Every_event_that_is_written_has_a_test()
    {
        var written = Sources("src").Where(f => f.Name != "AuditEvents.cs").SelectMany(f => Code().Matches(f.Text)).Select(m => m.Groups["code"].Value).Where(AuditEvents.All.ContainsKey).Distinct().ToList();
        // The search tests insert their entries themselves, so a code there proves nothing.
        var tested = string.Join('\n', Sources("tests").Where(f => f.Name is not ("AuditSearchTests.cs" or "AuditTrailTests.cs")).Select(f => f.Text));

        written.Should().HaveCountGreaterThan(50);
        written.Where(c => !tested.Contains(c, StringComparison.Ordinal)).Should().BeEmpty("an integration test must assert that the event is written");
    }

    [GeneratedRegex(@"(?:UPDATE|DELETE\s+FROM|TRUNCATE|MERGE\s+INTO)\s+(?:TABLE\s+|ONLY\s+)*platform\.audit_logs", RegexOptions.IgnoreCase)]
    private static partial Regex AuditChange();

    [Fact] // US-10-01-AC8, TS-10-007: the database refuses it as well (Audit_log_is_append_only)
    public async Task No_route_and_no_job_changes_the_audit_log()
    {
        AuditChange().IsMatch("DELETE FROM platform.audit_logs WHERE 1 = 1").Should().BeTrue();
        Sources("src").Where(f => AuditChange().IsMatch(f.Text)).Select(f => f.Name).Should().Equal(["AuditSealingJob.cs"], "it sets the seal, and the database allows it nothing else (AuditChainTests)");

        using var client = Pharmacy.Client();
        var routes = Pharmacy.Factory.Services.GetServices<Microsoft.AspNetCore.Routing.EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText!.Contains("/audit/", StringComparison.Ordinal)).ToList();
        routes.Should().HaveCountGreaterThan(3);
        routes.Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()!.HttpMethods.Single() != "GET").Select(e => e.RoutePattern.RawText).Should().BeEquivalentTo("/api/v1/audit/chain/verifications", "/api/v1/audit/exports");
        (await Pharmacy.Owner.DeleteAsync($"{Logs}/{Guid.NewGuid()}")).Status.Should().Be(405);

        const string Count = "SELECT count(*) FROM platform.audit_logs WHERE occurred_at < now() - interval '9 years'";
        await Pharmacy.ExecuteAsync("""
            INSERT INTO platform.audit_logs (id, organization_id, actor_user_id, action, entity_type, entity_id, correlation_id, occurred_at)
            VALUES (gen_random_uuid(), @o, @u, 'SALES.SALE_VOIDED', 'Sale', gen_random_uuid(), 'old', now() - interval '10 years')
            """, ("o", Pharmacy.OrganizationId), ("u", Pharmacy.OwnerId));
        foreach (var job in Pharmacy.Factory.Services.GetServices<IBackgroundJob>())
        {
            await job.RunAsync(CancellationToken.None);
        }

        (await Pharmacy.ScalarAsync<long>(Count)).Should().Be(1, "no job cleans up audit entries");
    }
}
