using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.ReportData;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Files of reports that are made in the background (US-09-19). What all background files share: FileExportTests.</summary>
public sealed class BackgroundReportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private const string Exports = "/api/v1/report-exports";

    public Task InitializeAsync() => pharmacy.PricesIncludeTaxAsync(false);

    public Task DisposeAsync()
    {
        pharmacy.Factory.Clock.Now = null;
        return Task.CompletedTask;
    }

    private Task<ApiResponse> RequestAsync(TestUser user, string type, object parameters, Guid? branch = null, string format = "csv")
        => user.PostAsync(Exports, new { reportType = type, branchId = branch ?? pharmacy.BranchId, parameters, format });

    private static async Task<(ApiResponse State, IReadOnlyList<IReadOnlyList<string>> Lines)> DownloadAsync(TestUser user, ApiResponse requested)
    {
        requested.Status.Should().Be(202, requested.Text);
        await user.Pharmacy.RunExportsAsync();
        var state = await user.GetAsync($"/api/v1/exports/{requested.Id}");
        state["status"].GetString().Should().Be("Completed", state.Text);
        var file = await user.GetAsync($"/api/v1/exports/{requested.Id}/file");
        file.Status.Should().Be(200);
        return (state, Csv.Parse(file.Text.TrimStart('\uFEFF'))!);
    }

    [Fact] // US-09-19-AC1 (10 x 12.50 = 125.00), TS-09-099, BR-09-015, FR-09-042 to FR-09-044
    public async Task A_background_file_has_the_rows_and_totals_of_the_report()
    {
        var (drawer, manager) = (await pharmacy.DrawerAsync(), await pharmacy.UserAsync(SystemRoles.Manager));
        var medicine = (await pharmacy.MedicineAsync(new { tradeNameEn = CatalogData.Unique("Medicine"), packSize = 1, price = new { packPrice = 12.5m }, prescriptionClass = "OTC", taxCategoryId = await pharmacy.TaxAsync(0) })).Id;
        await pharmacy.BatchAsync(medicine, 100, Date("2029-01-01"), 10);
        pharmacy.SetClock("2026-07-01T10:00:00");
        await drawer.SoldAsync(125, Line(medicine, 10));
        const string query = "profit?groupBy=medicine&preset=Today&sort=-netSales";

        var requested = await RequestAsync(manager, "profit", new { groupBy = "medicine", preset = "Today", sort = "-netSales" });
        requested["status"].GetString().Should().Be("Queued");
        var json = await manager.ReportAsync(query);
        var direct = await manager.CsvAsync(query + "&format=csv");
        pharmacy.SetClock("2026-07-02T10:00:00"); // "today" is the day of the request
        var (state, lines) = await DownloadAsync(manager, requested);

        lines.Should().BeEquivalentTo(direct, o => o.WithStrictOrdering());
        lines[1].Skip(3).Should().Equal("125.00", "100.00", "0.00", "100.00", "25.00", "20.00");
        lines[^1].Skip(3).Should().Equal(json["totals"].Numbers(Profit).Select(n => n?.ToString("0.00", CultureInfo.InvariantCulture)));
        (state["fileName"].GetString(), state["rowCount"].GetInt32()).Should().Be(("profit-by-medicine-2026-07-01-2026-07-01.csv", 1));
        var audited = JsonElement.Parse(await pharmacy.ScalarAsync<string>("SELECT jsonb_agg(after_json ORDER BY id)::text FROM platform.audit_logs WHERE action = 'FINANCE.REPORT_EXPORTED' AND entity_id = @e", ("e", requested.Id)));
        audited.EnumerateArray().Select(a => a.GetProperty("outcome").GetString()).Should().Equal("Queued", "Completed", "Downloaded");
        audited[1].GetProperty("parameters").GetRawText().Should().Be("""{"to": "2026-07-01", "from": "2026-07-01", "sort": "-netSales", "groupBy": "medicine"}""");
        audited[1].GetProperty("rowCount").GetInt32().Should().Be(1);
        (await pharmacy.Owner.GetAsync($"/api/v1/exports/{requested.Id}/file")).Status.Should().Be(404);
    }

    [Fact] // FR-09-043: more than 366 days and more than 5,000 rows; the headers in Arabic
    public async Task A_report_that_is_too_large_for_the_page_is_made_in_the_background()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        pharmacy.SetClock("2026-11-09T10:00:00");
        const string years = "from=2021-11-09&to=2026-11-09"; // 1,827 days
        (await manager.GetAsync(pharmacy.ReportUrl("sales/daily?" + years))).Code.Should().Be("REPORTS.RANGE_REQUIRES_EXPORT");

        var (state, lines) = await DownloadAsync(manager, await RequestAsync(manager, "sales/daily", new { from = "2021-11-09", to = "2026-11-09", lang = "ar" }));

        state["rowCount"].GetInt32().Should().Be(1827);
        lines.Should().HaveCount(1829);
        lines[0][0].Should().Be("تاريخ العمل");
        (await RequestAsync(manager, "sales/daily", new { from = "2021-11-08", to = "2026-11-09" })).Code.Should().Be("REPORTS.DATE_RANGE_TOO_LARGE");
    }

    [Fact] // US-09-19-AC2, TS-09-100
    public async Task Wrong_requests_queue_nothing()
    {
        var before = await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.file_exports");
        pharmacy.SetClock("2026-11-09T10:00:00");
        foreach (var (type, format, parameters, field, code) in new (string, string, object, string, string)[]
        {
            ("salaries", "csv", new { }, "reportType", "REPORTS.UNKNOWN_REPORT_TYPE"), ("sales/daily", "xlsx", new { preset = "Today" }, "format", "REPORTS.UNSUPPORTED_FORMAT"),
            ("sales/daily", "csv", new { }, "from", "REPORTS.INVALID_DATE_RANGE"), ("sales/daily", "csv", new { from = "2026-11-09", to = "2026-11-10" }, "to", "REPORTS.FUTURE_DATE_NOT_ALLOWED"),
            ("sales/daily", "csv", new { from = "yesterday", to = "2026-11-09" }, "from", "REPORTS.INVALID_DATE_RANGE"), ("profit", "csv", new { preset = "Today", groupBy = "cashier" }, "groupBy", "REPORTS.INVALID_GROUP_BY"),
            ("inventory/near-expiry", "csv", new { days = "731" }, "days", "REPORTS.INVALID_EXPIRY_WINDOW"),
        })
        {
            (await RequestAsync(pharmacy.Owner, type, parameters, format: format)).FieldError(field).Should().Be(code, type);
        }

        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.file_exports")).Should().Be(before);
    }

    [Fact] // US-09-19-AC3, TS-09-101, SPEC-09 §11 rule 4; another organization: D-03
    public async Task A_background_file_needs_the_permissions_of_the_report_and_of_exporting()
    {
        var (pharmacist, manager) = (await pharmacy.UserAsync(SystemRoles.Pharmacist), await pharmacy.UserAsync(SystemRoles.Manager));
        (await RequestAsync(pharmacist, "inventory/valuation", new { })).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "the report is allowed, the file is not");
        (await RequestAsync(manager, "inventory/valuation", new { }, pharmacy.OtherBranchId)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await RequestAsync(manager, "inventory/valuation", new { }, Guid.NewGuid())).Code.Should().Be("ORG.BRANCH_NOT_FOUND");
        (await manager.PostAsync(Exports, new { reportType = "supplier-aging", parameters = new { }, format = "csv" })).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "all branches together");
        (await pharmacy.Owner.PostAsync(Exports, new { reportType = "supplier-aging", parameters = new { }, format = "csv" })).Status.Should().Be(202);

        var waiting = await RequestAsync(manager, "inventory/valuation", new { });
        await pharmacy.ExecuteAsync("UPDATE identity.user_roles SET role_id = @r WHERE user_id = @u", ("r", await pharmacy.RoleIdAsync("PHARMACIST")), ("u", manager.Id));
        await pharmacy.RunExportsAsync();
        (await pharmacy.ScalarAsync<string>("SELECT failure_code FROM platform.file_exports WHERE id = @id", ("id", waiting.Id))).Should().Be("EXPORTS.PERMISSION_REVOKED");
    }

    [Theory] // US-09-19-AC3, BR-09-014: a file of several branches holds what its requester could see then
    [InlineData("operating-summary")]
    [InlineData("branch-comparison")]
    public async Task A_branch_that_was_taken_away_also_closes_the_finished_file(string report)
    {
        var owner = await pharmacy.UserAsync(SystemRoles.Owner, allBranches: true);
        Task ScopeAsync(bool all, Guid branch) => pharmacy.ExecuteAsync("UPDATE identity.users SET all_branches = @all WHERE id = @u; DELETE FROM identity.user_branches WHERE user_id = @u; INSERT INTO identity.user_branches (organization_id, user_id, branch_id, is_default) VALUES (@o, @u, @b, true)",
            ("all", all), ("b", branch), ("u", owner.Id), ("o", pharmacy.OrganizationId));
        Task<ApiResponse> AskAsync() => owner.PostAsync(Exports, new { reportType = report, parameters = new { preset = "Today" }, format = "csv" });
        async Task ClosedAsync(Guid export)
        {
            (await owner.GetAsync($"/api/v1/exports/{export}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
            (await owner.GetAsync($"/api/v1/exports/{export}/file")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
            (await owner.GetAsync("/api/v1/exports"))["items"].EnumerateArray().Should().NotContain(e => e.GetProperty("id").GetGuid() == export);
        }

        var (all, _) = await DownloadAsync(owner, await AskAsync());
        await ScopeAsync(false, pharmacy.BranchId);
        await ClosedAsync(all.Id);

        var (own, _) = await DownloadAsync(owner, await AskAsync());
        await ScopeAsync(false, pharmacy.OtherBranchId);
        await ClosedAsync(own.Id);

        // More rights than at the request: the file has only the branch that was asked for.
        var asked = await AskAsync();
        await ScopeAsync(true, pharmacy.BranchId);
        var (_, lines) = await DownloadAsync(owner, asked);
        if (report == "branch-comparison") lines.Should().HaveCount(3, "headers, one branch and the total");
    }

    [Fact] // FR-09-045
    public async Task A_fourth_unfinished_file_is_refused()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        for (var i = 0; i < 3; i++) (await RequestAsync(manager, "inventory/valuation", new { })).Status.Should().Be(202);
        var fourth = await RequestAsync(manager, "inventory/valuation", new { });
        (fourth.Status, fourth.Code).Should().Be((429, "EXPORTS.TOO_MANY"));
        await pharmacy.RunExportsAsync();
        (await RequestAsync(manager, "inventory/valuation", new { })).Status.Should().Be(202);
    }
}
