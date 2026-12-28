using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.Modules.Platform.Domain;
using Pharmacy.Modules.Platform.Infrastructure.Audit;

namespace Pharmacy.IntegrationTests;

/// <summary>The audit log as a file (US-10-05). What all background files share is in FileExportTests.</summary>
public sealed class AuditExportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Exports = "/api/v1/audit/exports";
    private static readonly string[] PriceChanges = ["CATALOG.PRICE_CHANGED"];
    private static readonly string[] Unknown = ["NO.SUCH_EVENT"];

    private Task RunJobAsync(string name) => pharmacy.Factory.Services.GetServices<IBackgroundJob>().Single(j => j.Name == name).RunAsync(default);

    /// <summary>Entries of one month that no other test uses, in the main branch, the other one and none, in turn.</summary>
    private Task FillAsync(string month, int count, string action = "CATALOG.PRICE_CHANGED")
        => pharmacy.ExecuteAsync("""
            INSERT INTO platform.audit_logs (id, organization_id, branch_id, actor_user_id, action, entity_type, entity_id, before_json, after_json, correlation_id, occurred_at, user_agent)
            SELECT gen_random_uuid(), @o, CASE n % 3 WHEN 0 THEN @main WHEN 1 THEN @other END, @u, @action, 'Medicine', gen_random_uuid(), '{"packPrice": 10.50}', jsonb_build_object('packPrice', n, 'name', 'بنادول "٥٠٠"'), 'c' || n,
                   (@month || '-10 00:00:00+00')::timestamptz + n * interval '1 second', '=cmd|calc'
            FROM generate_series(1, @n) n
            """, ("o", pharmacy.OrganizationId), ("main", pharmacy.BranchId), ("other", pharmacy.OtherBranchId), ("u", pharmacy.OwnerId), ("action", action), ("month", month), ("n", count));

    private async Task<(ApiResponse Export, byte[] File)> ExportAsync(TestUser user, string format, object filter)
    {
        var asked = await user.PostAsync(Exports, new { format, filter });
        asked.Status.Should().Be(202, asked.Text);
        asked["status"].GetString().Should().Be("Queued");
        await RunJobAsync("platform.file-exports");
        var done = await user.GetAsync($"/api/v1/exports/{asked.Id}");
        done["status"].GetString().Should().Be("Completed", done.Text);
        using var client = pharmacy.Client();
        client.DefaultRequestHeaders.Authorization = new("Bearer", user.Token);
        return (done, await client.GetByteArrayAsync(new Uri($"/api/v1/exports/{asked.Id}/file", UriKind.Relative)));
    }

    private static List<IReadOnlyList<string>> Rows(byte[] file) => [.. Csv.Parse(Encoding.UTF8.GetString(file).TrimStart('\uFEFF'))!];

    [Fact] // US-10-05-AC1, AC2, TS-10-029, TS-10-030, and TS-10-034 with an eighth of the million rows. The file expires after 24 hours instead of a signed address (D-06): FileExportTests
    public async Task A_large_export_is_made_in_the_background_and_audited()
    {
        await FillAsync("2025-10", 120_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var (export, file) = await ExportAsync(pharmacy.Owner, "csv", new { from = "2025-10-01", to = "2025-10-31" });

        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(72), "one million in ten minutes (NFR-10-007)");
        file.AsSpan(0, 3).ToArray().Should().Equal(Encoding.UTF8.GetPreamble());
        var rows = Rows(file);
        rows.Should().HaveCount(120_001);
        rows[0].Take(3).Should().Equal("occurredAtUtc", "eventCode", "category");
        rows[1][0].Should().Be("2025-10-11T09:20:00.000000Z", "newest first, as in the search");
        rows[1][11].Should().Be("""{"packPrice": 10.50}""");
        rows[1][14].Should().Be("'=cmd|calc", "a spreadsheet must not run it");
        export["rowCount"].GetInt64().Should().Be(120_000);
        (export["expiresAt"].GetDateTimeOffset() - export["completedAt"].GetDateTimeOffset()).Should().Be(TimeSpan.FromHours(24));

        var audit = JsonSerializer.Deserialize<JsonElement>(await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'AUDIT.LOGS_EXPORTED' AND entity_id = @e", ("e", export.Id)));
        audit.GetProperty("rowCount").GetInt64().Should().Be(120_000);
        audit.GetProperty("filter").GetProperty("from").GetString().Should().Be("2025-10-01");
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(n.type || ' ' || r.user_id || ' ' || n.entity_type, ',') FROM platform.notifications n JOIN platform.notification_recipients r ON r.notification_id = n.id WHERE n.entity_id = @e", ("e", export.Id)))
            .Should().Be($"EXPORT_READY {pharmacy.OwnerId} FileExport", "one, to the requester, with the export and not the address of the file");
    }

    [Fact] // US-10-05-AC3, TS-10-031
    public async Task Too_many_entries_are_refused_before_anything_is_made()
    {
        await FillAsync("2025-06", 12);
        await using var host = pharmacy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton(new AuditExportLimit(10)))); // a million rows would take minutes
        using var client = host.CreateClient();
        var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u AND revoked_at IS NULL LIMIT 1", ("u", pharmacy.OwnerId));
        client.DefaultRequestHeaders.Authorization = new("Bearer", host.Services.GetRequiredService<TokenService>().CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session));
        async Task<ApiResponse> AskAsync(string correlation)
        {
            using var body = JsonContent.Create(new { format = "csv", filter = new { from = "2025-06-01", to = "2025-06-30", correlationId = correlation.Length == 0 ? null : correlation } });
            using var response = await client.PostAsync(new Uri(Exports, UriKind.Relative), body);
            return await TestUser.ReadAsync(response);
        }

        var refused = await AskAsync("");

        (refused.Status, refused.Code).Should().Be((422, "AUDIT.EXPORT_TOO_LARGE"));
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.file_exports WHERE parameters->'filter'->>'from' = '2025-06-01'")).Should().Be(0);
        (await AskAsync("c1")).Status.Should().Be(202);
        new AuditExportLimit().MaxRows.Should().Be(1_000_000);
    }

    [Fact] // US-10-05-AC4, TS-10-032 (CS-07)
    public async Task The_file_has_what_the_search_of_the_same_user_shows()
    {
        await FillAsync("2025-07", 30);
        await FillAsync("2025-07", 3, "ORG.BRANCH_UPDATED");
        var auditor = await pharmacy.CustomUserAsync("audit.logs.read", "audit.logs.export", "notifications.read");

        var (_, file) = await ExportAsync(auditor, "csv", new { from = "2025-07-01", to = "2025-07-31", eventCodes = PriceChanges });

        var search = await auditor.GetAsync("/api/v1/audit/logs?from=2025-07-01&to=2025-07-31&eventCodes=CATALOG.PRICE_CHANGED&limit=200");
        var rows = Rows(file).Skip(1).ToList();
        rows.Select(r => r[16]).Should().Equal(search["items"].EnumerateArray().Select(i => i.GetProperty("id").GetString()!)).And.HaveCount(10);
        rows.Should().OnlyContain(r => r[8] == pharmacy.BranchId.ToString());
        (await auditor.PostAsync(Exports, new { format = "csv", filter = new { from = "2025-07-01", to = "2025-07-31", branchId = pharmacy.OtherBranchId } })).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
    }

    [Fact] // US-10-05-AC4: the rights of the moment in which the file is made count
    public async Task A_right_that_ended_since_gives_no_file()
    {
        await FillAsync("2025-08", 3);
        var auditor = await pharmacy.CustomUserAsync("audit.logs.read", "audit.logs.export", "notifications.read");
        var asked = await auditor.PostAsync(Exports, new { format = "csv", filter = new { from = "2025-08-01", to = "2025-08-31" } });
        await pharmacy.ExecuteAsync("DELETE FROM identity.role_permissions WHERE permission_code = 'audit.logs.export' AND role_id IN (SELECT role_id FROM identity.user_roles WHERE user_id = @u)", ("u", auditor.Id));

        await RunJobAsync("platform.file-exports");

        (await pharmacy.ScalarAsync<string>("SELECT status || ' ' || failure_code FROM platform.file_exports WHERE id = @e", ("e", asked.Id))).Should().Be("Failed EXPORTS.PERMISSION_REVOKED");
        (await auditor.GetAsync($"/api/v1/exports/{asked.Id}/file")).Status.Should().BeOneOf(403, 404);
    }

    [Fact] // US-10-05-AC4, FR-10-013: a file without a branch filter holds what its requester could see then
    public async Task A_branch_that_was_taken_away_also_closes_the_finished_file()
    {
        await FillAsync("2025-05", 6);
        var auditor = await pharmacy.CustomUserAsync("audit.logs.read", "audit.logs.export", "notifications.read");
        Task ScopeAsync(bool all, Guid branch) => pharmacy.ExecuteAsync("UPDATE identity.users SET all_branches = @all WHERE id = @u; UPDATE identity.user_branches SET branch_id = @b WHERE user_id = @u", ("all", all), ("b", branch), ("u", auditor.Id));
        async Task ClosedAsync(Guid export)
        {
            (await auditor.GetAsync($"/api/v1/exports/{export}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
            (await auditor.GetAsync($"/api/v1/exports/{export}/file")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
            (await auditor.GetAsync("/api/v1/exports"))["items"].EnumerateArray().Should().NotContain(e => e.GetProperty("id").GetGuid() == export);
        }

        await ScopeAsync(true, pharmacy.BranchId);
        var (all, file) = await ExportAsync(auditor, "csv", new { from = "2025-05-01", to = "2025-05-31" });
        Rows(file).Should().HaveCount(7);
        await ScopeAsync(false, pharmacy.BranchId);
        await ClosedAsync(all.Id);

        var (own, ownFile) = await ExportAsync(auditor, "csv", new { from = "2025-05-01", to = "2025-05-31" });
        Rows(ownFile).Should().HaveCount(3);
        await ScopeAsync(false, pharmacy.OtherBranchId);
        await ClosedAsync(own.Id);

        // More rights than at the request: the file still has what was asked for, so what was checked is what is in it.
        var asked = await auditor.PostAsync(Exports, new { format = "csv", filter = new { from = "2025-05-01", to = "2025-05-31" } });
        await ScopeAsync(true, pharmacy.OtherBranchId);
        await RunJobAsync("platform.file-exports");
        (await auditor.GetAsync($"/api/v1/exports/{asked.Id}"))["rowCount"].GetInt64().Should().Be(2);
    }

    [Fact] // US-10-05-AC5, TS-10-033, and the validation rules VR-10-005 and VR-10-006
    public async Task Only_the_requester_with_the_permission_gets_the_file()
    {
        await FillAsync("2025-09", 3);
        var (export, _) = await ExportAsync(pharmacy.Owner, "jsonl", new { from = "2025-09-01", to = "2025-09-30" });
        var second = await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);

        foreach (var url in new[] { $"/api/v1/exports/{export.Id}", $"/api/v1/exports/{export.Id}/file" })
        {
            (await second.GetAsync(url)).Code.Should().Be("COMMON.NOT_FOUND");
        }

        (await (await pharmacy.UserAsync(SystemRoles.Manager)).PostAsync(Exports, new { format = "csv", filter = new { from = "2025-09-01", to = "2025-09-30" } })).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        async Task RefusedAsync(object body, string code) => (await pharmacy.Owner.PostAsync(Exports, body)).Code.Should().Be(code);
        await RefusedAsync(new { format = "xlsx", filter = new { from = "2025-09-01", to = "2025-09-30" } }, "COMMON.VALIDATION_FAILED");
        await RefusedAsync(new { format = "csv" }, "AUDIT.INVALID_DATE_RANGE");
        await RefusedAsync(new { format = "csv", filter = new { from = "2024-01-01", to = "2025-09-30" } }, "AUDIT.INVALID_DATE_RANGE");
        await RefusedAsync(new { format = "csv", filter = new { from = "2025-09-01", to = "2025-09-30", eventCodes = Unknown } }, "AUDIT.UNKNOWN_EVENT_CODE");
    }

    [Fact] // Edge case of US-10-05
    public async Task Nothing_found_gives_a_file_with_the_header_only()
    {
        var (export, file) = await ExportAsync(pharmacy.Owner, "csv", new { from = "2025-01-01", to = "2025-01-31" });

        Rows(file).Should().ContainSingle();
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications WHERE type = 'EXPORT_READY' AND entity_id = @e", ("e", export.Id))).Should().Be(1);
    }

    [Fact] // The JSON file has everything that is needed to calculate the seals again without the database (SPEC-10 §8.5)
    public async Task An_auditor_can_check_the_seals_of_the_file()
    {
        await FillAsync("2025-11", 5);
        await RunJobAsync("platform.audit-sealing");

        var (_, file) = await ExportAsync(pharmacy.Owner, "jsonl", new { from = "2025-11-01", to = "2025-11-30" });

        file[0].Should().Be((byte)'{', "no byte order mark");
        var lines = Encoding.UTF8.GetString(file).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonSerializer.Deserialize<JsonElement>(l)).ToList();
        lines.Should().HaveCount(5);
        foreach (var e in lines)
        {
            string? Text(string name) => e.GetProperty(name).GetString();
            string? Raw(string name) => e.GetProperty(name).ValueKind == JsonValueKind.Null ? null : e.GetProperty(name).GetRawText();
            Guid? Id(string name) => Text(name) is { } id ? Guid.Parse(id) : null;
            var content = new SealedContent(Id("id")!.Value, pharmacy.OrganizationId, Id("branchId"), Text("eventCode")!, Text("actorType")!, Id("actorUserId"), Text("entityType")!, Id("entityId")!.Value,
                Raw("before"), Raw("after"), Text("ipAddress"), Text("userAgent"), Text("correlationId")!, e.GetProperty("occurredAtUtc").GetDateTime());
            AuditChain.Hash(content, e.GetProperty("chainSequence").GetInt64(), Text("previousHash")!).Should().Be(Text("hash"));
        }

        lines[0].GetProperty("actorName").GetString().Should().Be("Omar Owner");
    }
}
