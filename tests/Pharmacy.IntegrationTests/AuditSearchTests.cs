using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-04: audit log search.</summary>
public sealed partial class AuditSearchTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Logs = "/api/v1/audit/logs";

    private async Task<Guid> AddAsync(string action, string at, Guid? branch, Guid? actor = null, string entityType = "Medicine", Guid? entity = null, string correlation = "c", string? before = null, string? after = null, int count = 1)
    {
        var id = entity ?? Guid.NewGuid();
        await pharmacy.ExecuteAsync("""
            INSERT INTO platform.audit_logs (id, organization_id, branch_id, actor_user_id, action, entity_type, entity_id, before_json, after_json, correlation_id, occurred_at)
            SELECT gen_random_uuid(), @o, @b, @u, @a, @t, @e, @before::jsonb, @after::jsonb, @c, @at::timestamptz + (n / 7) * interval '1 microsecond' FROM generate_series(1, @n) n
            """, ("o", pharmacy.OrganizationId), ("b", (object?)branch ?? DBNull.Value), ("u", actor ?? pharmacy.OwnerId), ("a", action), ("t", entityType), ("e", id),
            ("before", (object?)before ?? DBNull.Value), ("after", (object?)after ?? DBNull.Value), ("c", correlation), ("at", at), ("n", count));
        return id;
    }

    private static List<Guid> Ids(ApiResponse page) => [.. page["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];

    private static async Task<List<ApiResponse>> AllPagesAsync(TestUser user, string url)
    {
        var pages = new List<ApiResponse>();
        string? cursor = null;
        do
        {
            var page = await user.GetAsync(url + (cursor is null ? "" : $"&cursor={cursor}"));
            page.Status.Should().Be(200, page.Text);
            pages.Add(page);
            cursor = page["nextCursor"].GetString();
        }
        while (cursor is not null);
        return pages;
    }

    [Fact] // US-10-04-AC1, TS-10-021: several entries share one timestamp, as entries of one transaction do
    public async Task Cursors_return_every_entry_exactly_once_newest_first()
    {
        await AddAsync("SALES.SALE_VOIDED", "2025-11-15T10:00:00Z", pharmacy.BranchId, count: 500);
        await AddAsync("SALES.SALE_COMPLETED", "2025-11-15T10:00:00Z", pharmacy.BranchId);

        var pages = await AllPagesAsync(pharmacy.Owner, Logs + "?from=2025-11-01&to=2025-11-30&eventCodes=SALES.SALE_VOIDED&limit=50");

        pages.Should().HaveCount(10).And.OnlyContain(p => p["items"].GetArrayLength() == 50);
        pages.SelectMany(Ids).Should().HaveCount(500).And.OnlyHaveUniqueItems();
        pages.SelectMany(p => p["items"].EnumerateArray()).Select(i => i.GetProperty("occurredAt").GetDateTimeOffset()).Should().BeInDescendingOrder();
    }

    [Fact] // US-10-04-AC2, TS-10-022
    public async Task Filters_are_combined()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var medicine = await AddAsync("CATALOG.PRICE_CHANGED", "2025-08-10T10:00:00Z", null, correlation: "req-1");
        await AddAsync("CATALOG.PRICE_CHANGED", "2025-08-10T10:00:00Z", null, actor: pharmacist.Id, entity: medicine);
        await AddAsync("CATALOG.PRICE_CHANGED", "2025-08-10T10:00:00Z", null);
        await AddAsync("SALES.SALE_VOIDED", "2025-08-10T10:00:00Z", pharmacy.BranchId, entityType: "Sale", correlation: "req-1");
        const string Range = "?from=2025-08-01&to=2025-08-31";
        async Task<int> CountAsync(string filter) => (await pharmacy.Owner.GetAsync(Logs + Range + filter))["items"].GetArrayLength();

        var one = await pharmacy.Owner.GetAsync($"{Logs}{Range}&actorUserId={pharmacy.OwnerId}&entityType=Medicine&entityId={medicine}&outcome=Succeeded");
        one["items"].GetArrayLength().Should().Be(1);
        one["items"][0].GetProperty("actorName").GetString().Should().Be("Omar Owner");
        one["items"][0].GetProperty("actorActive").GetBoolean().Should().BeTrue();

        (await CountAsync("")).Should().Be(4);
        (await CountAsync($"&entityId={medicine}")).Should().Be(2);
        (await CountAsync("&correlationId=req-1")).Should().Be(2);
        (await CountAsync("&category=Financial&outcome=Failed")).Should().Be(0);
        (await CountAsync($"&branchId={pharmacy.BranchId}")).Should().Be(1);
        (await CountAsync("&eventCodes=SALES.SALE_VOIDED,CATALOG.PRICE_CHANGED")).Should().Be(4);
        (await CountAsync("&eventCodes=SALES.SALE_VOIDED&eventCodes=SALES.SALE_COMPLETED")).Should().Be(1);

        await pharmacy.ExecuteAsync("UPDATE identity.users SET status = 'Deactivated' WHERE id = @u", ("u", pharmacist.Id));
        (await pharmacy.Owner.GetAsync($"{Logs}{Range}&actorUserId={pharmacist.Id}"))["items"][0].GetProperty("actorActive").GetBoolean().Should().BeFalse();
    }

    [Fact] // Days are days of the branch: Cairo is UTC+2 in winter. On 2026-04-24 midnight does not exist there (summer time starts).
    public async Task Dates_are_days_of_the_branch_time_zone()
    {
        await AddAsync("SALES.SALE_VOIDED", "2025-01-09T21:59:59Z", pharmacy.BranchId);
        var first = await AddAsync("SALES.SALE_VOIDED", "2025-01-09T22:00:00Z", pharmacy.BranchId);
        var last = await AddAsync("SALES.SALE_VOIDED", "2025-01-10T21:59:59Z", pharmacy.BranchId);
        await AddAsync("SALES.SALE_VOIDED", "2025-01-10T22:00:00Z", pharmacy.BranchId);

        var day = await pharmacy.Owner.GetAsync(Logs + "?from=2025-01-10&to=2025-01-10");

        day["items"].EnumerateArray().Select(i => i.GetProperty("entityId").GetGuid()).Should().Equal(last, first);
        (await pharmacy.Owner.GetAsync(Logs + "?from=2026-04-24&to=2026-04-24")).Status.Should().Be(200);
    }

    [Fact] // US-10-04-AC3, TS-10-023 (sealing is deferred, D-11)
    public async Task The_detail_shows_only_the_changed_fields()
    {
        var medicine = await AddAsync("CATALOG.PRICE_CHANGED", "2025-07-01T10:00:00Z", null, correlation: "req-9", before: """{"price":"45.0000","name":"A"}""", after: """{"price":"47.5000","name":"A"}""");
        var id = Ids(await pharmacy.Owner.GetAsync($"{Logs}?from=2025-07-01&to=2025-07-01&entityId={medicine}")).Single();

        var detail = await pharmacy.Owner.GetAsync($"{Logs}/{id}");

        detail["changes"].GetRawText().Should().Be("""{"price":{"before":"45.0000","after":"47.5000"}}""");
        detail["entry"].GetProperty("correlationId").GetString().Should().Be("req-9");
        var list = await AddAsync("CATALOG.BARCODE_REMOVED", "2025-07-02T10:00:00Z", null, before: """[{"code":"1"}]""", after: "[]");
        var old = Ids(await pharmacy.Owner.GetAsync($"{Logs}?from=2025-07-02&to=2025-07-02&entityId={list}")).Single();
        (await pharmacy.Owner.GetAsync($"{Logs}/{old}"))["changes"].GetRawText().Should().Be("""{"items":{"before":[{"code":"1"}],"after":[]}}""", "older entries of barcodes are lists");

        detail["sealStatus"].GetString().Should().Be("Unsealed", "the job that seals does not run here (AuditChainTests)");
        (await pharmacy.Owner.GetAsync($"{Logs}/{Guid.NewGuid()}")).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // US-10-04-AC4/AC5, TS-10-024 (CS-07)
    public async Task A_branch_manager_sees_only_entries_of_the_own_branch_in_full_pages()
    {
        await AddAsync("SALES.SALE_VOIDED", "2025-05-05T10:00:00Z", pharmacy.BranchId, count: 6);
        await AddAsync("SALES.SALE_VOIDED", "2025-05-05T10:00:00Z", pharmacy.OtherBranchId, count: 6);
        await AddAsync("IDENTITY.USER_ROLES_CHANGED", "2025-05-05T10:00:00Z", null, count: 6);
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        const string Url = Logs + "?from=2025-05-01&to=2025-05-31&limit=3";

        var pages = await AllPagesAsync(manager, Url);

        pages.Select(p => p["items"].GetArrayLength()).Should().Equal(3, 3);
        pages.SelectMany(p => p["items"].EnumerateArray()).Should().OnlyContain(i => i.GetProperty("branchId").GetGuid() == pharmacy.BranchId);
        (await manager.GetAsync($"{Url}&branchId={pharmacy.OtherBranchId}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await manager.GetAsync($"{Url}&branchId={Guid.NewGuid()}")).Status.Should().Be(404);
        foreach (var hidden in (await AllPagesAsync(pharmacy.Owner, Url)).SelectMany(p => p["items"].EnumerateArray())
            .Where(i => i.GetProperty("branchId").ValueKind == System.Text.Json.JsonValueKind.Null || i.GetProperty("branchId").GetGuid() != pharmacy.BranchId).Take(12))
        {
            (await manager.GetAsync($"{Logs}/{hidden.GetProperty("id").GetGuid()}")).Status.Should().Be(403);
        }
    }

    [Theory] // US-10-04-AC7, TS-10-026
    [InlineData("?from=2025-01-01&to=2026-02-05", "AUDIT.INVALID_DATE_RANGE")] // 400 days
    [InlineData("?from=2025-02-01&to=2025-01-01", "AUDIT.INVALID_DATE_RANGE")]
    [InlineData("?from=2025-02-01", "AUDIT.INVALID_DATE_RANGE")]
    [InlineData("?from=2025-01-01&to=2025-01-31&eventCodes=NOPE", "AUDIT.UNKNOWN_EVENT_CODE")]
    [InlineData("?from=2025-01-01&to=2025-01-31&limit=500", "COMMON.VALIDATION_FAILED")]
    [InlineData("?from=2025-01-01&to=2025-01-31&cursor=abc", "COMMON.VALIDATION_FAILED")]
    public async Task Invalid_searches_are_refused(string query, string code)
    {
        var response = await pharmacy.Owner.GetAsync(Logs + query);

        response.Status.Should().Be(400);
        response.Code.Should().Be(code);
    }

    [GeneratedRegex(@"(?:AuditAsync|new AuditEntry)\((?<arguments>[^;]*);", RegexOptions.Singleline)]
    private static partial Regex AuditCall();

    [GeneratedRegex("\"(?<code>[A-Z]+\\.[A-Z_]+)\"")]
    private static partial Regex EventCode();

    [Fact] // US-10-02-AC2, FR-10-006: the search and its filter know every event the application writes
    public void Every_event_code_in_the_source_is_in_the_catalog()
    {
        var source = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src"));
        var written = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => AuditCall().Matches(File.ReadAllText(f))).SelectMany(m => EventCode().Matches(m.Groups["arguments"].Value)).Select(m => m.Groups["code"].Value).Distinct().ToList();

        written.Should().Contain("ORG.BRANCH_UPDATED").And.BeSubsetOf(AuditEvents.All.Keys);
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
