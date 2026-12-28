using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using static Pharmacy.IntegrationTests.CashDrawer;
using static Pharmacy.IntegrationTests.PayablesData;

namespace Pharmacy.IntegrationTests;

/// <summary>Balances and aging of the suppliers (US-05-21, US-09-13), and the nightly check of the accounts (NFR-05-007).</summary>
public sealed class SupplierAgingTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static readonly string[] Buckets = ["notDue", "days1To30", "days31To60", "days61To90", "over90"];
    private static readonly string[] Figures = ["openingBalance", .. Buckets, "unappliedCredits", "balance", "overdue"];

    private string Aging(Guid? branch = null) => $"/api/v1/branches/{branch ?? pharmacy.BranchId}/supplier-aging";

    private static decimal?[]? RowOf(ApiResponse report, Guid supplier)
    {
        report.Status.Should().Be(200, report.Text);
        return report.Items().Where(r => r.GetProperty("supplier").GetProperty("id").GetGuid() == supplier).Select(r => r.Numbers(Figures)).SingleOrDefault();
    }

    [Fact] // US-05-21-AC1, US-09-13-AC1, TS-05-089, TS-09-075, FR-09-031, FR-09-032; the invoices are due 30 days after their date
    public async Task Open_invoices_are_sorted_by_days_past_the_due_date()
    {
        var supplier = await pharmacy.SupplierAsync();
        foreach (var (amount, dated) in new[] { (100m, "2026-11-25"), (200m, "2026-10-20"), (300m, "2026-09-01"), (400m, "2026-07-01") })
        {
            await pharmacy.SupplierInvoiceAsync(supplier, amount, ReportData.Date(dated).AddDays(30), ReportData.Date(dated));
        }

        await pharmacy.DebitNoteAsync(supplier, 30, ReportData.Date("2026-11-10"));
        (await pharmacy.Owner.PostAsync(pharmacy.PaymentsUrl(), Payment(supplier, 20, ReportData.Date("2026-11-20")), key: NewKey())).Status.Should().Be(201);
        decimal?[] expected = [0, 100, 200, 300, 0, 400, 50, 950, 900];

        var report = await pharmacy.Owner.GetAsync($"{Aging()}?asOf=2026-11-30");

        RowOf(report, supplier).Should().Equal(expected);
        report["meta"].GetProperty("asOf").GetString().Should().Be("2026-11-30");
        foreach (var url in new[] { "/api/v1/supplier-aging", "/api/v1/reports/supplier-aging", pharmacy.ReportUrl("supplier-aging") })
        {
            RowOf(await pharmacy.Owner.GetAsync($"{url}?asOf=2026-11-30"), supplier).Should().Equal(expected, url);
        }

        RowOf(await pharmacy.Owner.GetAsync($"{Aging()}?asOf=2026-08-01"), supplier).Should().Equal(0, 0, 400, 0, 0, 0, 0, 400, 400);
        RowOf(await pharmacy.Owner.GetAsync($"{Aging()}?asOf=2026-06-30"), supplier).Should().BeNull();
    }

    [Theory] // The limits of the buckets
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(30, 2)]
    [InlineData(31, 3)]
    [InlineData(60, 3)]
    [InlineData(61, 4)]
    [InlineData(90, 4)]
    [InlineData(91, 5)]
    public async Task An_invoice_moves_to_the_next_bucket_on_the_right_day(int daysLate, int column)
    {
        var (supplier, date) = (await pharmacy.SupplierAsync(), ReportData.Date("2026-11-30"));
        await pharmacy.SupplierInvoiceAsync(supplier, 10, date.AddDays(-daysLate), date.AddDays(-100));
        var row = RowOf(await pharmacy.Owner.GetAsync($"{Aging()}?asOf=2026-11-30"), supplier)!;
        row[column].Should().Be(10);
        row[1..6].Sum().Should().Be(10);
    }

    [Fact] // An opening balance has no invoice, so it is its own column, or credit when the supplier owes us
    public async Task An_opening_balance_is_shown_apart_from_the_buckets()
    {
        var (owed, owing, today) = (await pharmacy.SupplierAsync(), await pharmacy.SupplierAsync(), (await pharmacy.StockContextAsync()).BusinessDate);
        foreach (var (supplier, amount) in new[] { (owed, 1250m), (owing, -80m) })
        {
            (await pharmacy.Owner.PostAsync($"/api/v1/branches/{pharmacy.BranchId}/suppliers/{supplier}/opening-balance", new { amount, asOfDate = today.AddDays(-200).Iso() }, key: NewKey())).Status.Should().Be(201);
        }

        (await pharmacy.Owner.PostAsync(pharmacy.PaymentsUrl(), Payment(owed, 250, today), key: NewKey())).Status.Should().Be(201);
        var report = await pharmacy.Owner.GetAsync($"{Aging()}?pageSize=100");
        RowOf(report, owed).Should().Equal(1250, 0, 0, 0, 0, 0, 250, 1000, 0);
        RowOf(report, owing).Should().Equal(0, 0, 0, 0, 0, 0, 80, -80, 0);
        report["totals"].Numbers("balance").Should().Equal(report.Items().Sum(r => r.GetProperty("balance").GetDecimal()));
    }

    [Fact] // US-05-21-AC2, AC3, US-09-13-AC2, AC3, TS-05-090, TS-05-091, TS-09-076, TS-09-077, BR-02-015 (CS-07)
    public async Task The_report_needs_the_permission_the_branch_and_a_possible_date()
    {
        var today = (await pharmacy.StockContextAsync()).BusinessDate;
        var (keeper, accountant) = (await pharmacy.UserAsync(SystemRoles.Inventory), await pharmacy.UserAsync(SystemRoles.Accountant));
        foreach (var path in new[] { "supplier-aging", "reports/supplier-aging" })
        {
            (await keeper.GetAsync($"/api/v1/branches/{pharmacy.BranchId}/{path}")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
            (await accountant.GetAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/{path}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
            (await accountant.GetAsync($"/api/v1/{path}")).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "it shows all branches");
        }

        // The scope alone is not enough, and neither is the permission alone.
        (await (await pharmacy.UserAsync(SystemRoles.Accountant, allBranches: true)).GetAsync("/api/v1/supplier-aging")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacy.Owner.GetAsync($"{Aging()}?asOf={today.AddDays(1).Iso()}")).FieldError("asOf").Should().Be("REPORTS.FUTURE_DATE_NOT_ALLOWED");
        (await pharmacy.Owner.GetAsync($"{Aging()}?format=xlsx")).FieldError("format").Should().Be("REPORTS.UNSUPPORTED_FORMAT");
        (await pharmacy.Owner.GetAsync($"{Aging()}?sort=phone")).FieldError("sort").Should().Be("REPORTS.INVALID_PAGINATION");
    }

    [Fact] // US-05-21-AC1: the file
    public async Task The_report_is_a_csv_file_with_totals()
    {
        var (branch, supplier) = (pharmacy.OtherBranchId, await pharmacy.SupplierAsync());
        await pharmacy.SupplierInvoiceAsync(supplier, 75.5m, ReportData.Date("2026-11-30"), ReportData.Date("2026-11-01"), branch);
        var csv = await pharmacy.Owner.CsvAsync("supplier-aging?format=csv&asOf=2026-11-30", branch);

        csv[0].Should().Equal("Supplier code", "Supplier in Arabic", "Supplier", "Opening balance", "Not due", "1-30 days late", "31-60 days late", "61-90 days late", "More than 90 days late", "Unapplied credits", "Owed to the supplier", "Overdue");
        csv[^1][0].Should().Be("Total");
        csv.Skip(1).SkipLast(1).Sum(l => decimal.Parse(l[10], System.Globalization.CultureInfo.InvariantCulture)).Should().Be(decimal.Parse(csv[^1][10], System.Globalization.CultureInfo.InvariantCulture));
        csv.Should().ContainSingle(l => l[4] == "75.50" && l[10] == "75.50" && l[0] != "Total");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE action = 'FINANCE.REPORT_EXPORTED' AND after_json ->> 'report' = 'supplier-aging'")).Should().BeGreaterThan(0);
    }

    [Fact] // NFR-05-007
    public async Task The_nightly_check_reports_what_does_not_match()
    {
        var today = (await pharmacy.StockContextAsync()).BusinessDate;
        var supplier = await pharmacy.SupplierAsync();
        var invoice = await pharmacy.SupplierInvoiceAsync(supplier, 100, today, today);
        var untouched = await pharmacy.SupplierInvoiceAsync(supplier, 100, today, today);
        var payment = await pharmacy.Owner.PostAsync(pharmacy.PaymentsUrl(), Payment(supplier, 60, today, (invoice, 40)), key: NewKey());
        payment.Status.Should().Be(201, payment.Text);
        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
        Task RunAsync() => ActivatorUtilities.CreateInstance<PayablesCheckJob>(pharmacy.Factory.Services).RunAsync(CancellationToken.None);
        Task<long> NotifiedAsync() => pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications n JOIN platform.notification_recipients r ON r.notification_id = n.id WHERE n.type = 'PAYABLES_DRIFT_DETECTED' AND r.user_id = @u", ("u", accountant.Id));

        await RunAsync();
        (await NotifiedAsync()).Should().Be(0, "everything matches");

        await pharmacy.ExecuteAsync("UPDATE procurement.supplier_invoices SET paid_amount = 50 WHERE id = @i", ("i", invoice));
        await pharmacy.ExecuteAsync("UPDATE procurement.supplier_payments SET allocated_amount = 60 WHERE id = @p", ("p", payment.Id));
        await RunAsync();
        await RunAsync();

        (await NotifiedAsync()).Should().Be(1, "it is told once a day");
        var found = await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'PROCUREMENT.PAYABLES_DRIFT_DETECTED' ORDER BY id DESC LIMIT 1");
        found.Should().Contain(invoice.ToString()).And.Contain(payment.Id.ToString()).And.NotContain(untouched.ToString());
        await pharmacy.ExecuteAsync("UPDATE procurement.supplier_invoices SET paid_amount = 40 WHERE id = @i", ("i", invoice));
        await pharmacy.ExecuteAsync("UPDATE procurement.supplier_payments SET allocated_amount = 40 WHERE id = @p", ("p", payment.Id));
        pharmacy.Factory.Services.GetServices<Pharmacy.BuildingBlocks.Infrastructure.Jobs.IBackgroundJob>().Should().ContainSingle(j => j.Name == "procurement.payables-check");
    }
}

/// <summary>Random operations of two months: the report always agrees with the ledger, with what is open now, and with what it said on the day itself.</summary>
public sealed class SupplierAgingHistoryTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Owed = "openingBalance", Credits = "unappliedCredits", Balance = "balance";
    private static readonly string[] Buckets = ["notDue", "days1To30", "days31To60", "days61To90", "over90"];

    private Guid[] Branches => [pharmacy.BranchId, pharmacy.OtherBranchId];

    [Theory] // US-05-21, RC-07, SAC-05-10, SPEC-05 §18
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task The_report_agrees_with_the_ledger_on_every_day(int seed, bool backdated)
    {
        var random = new Random(seed);
        var suppliers = new List<Guid>();
        for (var i = 0; i < 3; i++) suppliers.Add(await pharmacy.SupplierAsync());
        var invoices = new List<(Guid Id, Guid Supplier, Guid Branch, decimal Total)>();
        var payments = new List<(Guid Id, Guid Supplier, Guid Branch)>();
        var (start, said, done) = (ReportData.Date("2026-10-20"), new Dictionary<(DateOnly, Guid?), string>(), new Dictionary<string, int>());

        pharmacy.SetClock($"{start.Iso()}T09:00:00");
        await OpenAsync(suppliers[0], Branches[0], 700.25m, start);
        await OpenAsync(suppliers[0], Branches[1], -120.5m, start);
        for (var day = start; day < start.AddDays(60); day = day.AddDays(1))
        {
            pharmacy.SetClock($"{day.Iso()}T10:00:00");
            for (var i = random.Next(4); i > 0; i--) await StepAsync(day);
            foreach (var branch in Branches.Select(b => (Guid?)b).Append(null))
            {
                var report = await ReportAsync(branch, null);
                await CheckAsync(report, suppliers, branch, day);
                await CheckNowAsync(report, suppliers, branch, day);
                said[(day, branch)] = Text(report);
            }
        }

        done.Values.Should().HaveCount(7).And.OnlyContain(n => n > 0, string.Join(", ", done));
        foreach (var ((day, branch), then) in said)
        {
            var report = await ReportAsync(branch, day);
            await CheckAsync(report, suppliers, branch, day);
            if (!backdated)
            {
                Text(report).Should().Be(then, $"seed {seed}: the past does not change ({day:yyyy-MM-dd})");
            }
        }

        await pharmacy.AssertPayablesAsync();

        async Task StepAsync(DateOnly day)
        {
            var (supplier, branch) = (suppliers[random.Next(3)], Branches[random.Next(2)]);
            var amount = random.Next(1, 100_000) / 100m;
            switch (random.Next(12))
            {
                case 0 or 1:
                    await OpenAsync(supplier, branch, random.Next(3) == 0 ? -amount : amount, backdated ? day.AddDays(-random.Next(3)) : day);
                    break;
                case 2 or 3 or 4 or 5:
                    invoices.Add((await pharmacy.SupplierInvoiceAsync(supplier, amount, day.AddDays(random.Next(-100, 40)), day, branch), supplier, branch, amount));
                    Count("invoice", true);
                    break;
                case 6 when invoices.Count > 0:
                    var invoice = invoices[random.Next(invoices.Count)];
                    if ((await pharmacy.SupplierInvoiceStateAsync(invoice.Id)).Status == "Posted")
                    {
                        await pharmacy.CancelSupplierInvoiceAsync(invoice.Supplier, invoice.Id, invoice.Total, day, invoice.Branch);
                        Count("cancellation", true);
                    }

                    break;
                case 7:
                    await pharmacy.DebitNoteAsync(supplier, amount, day, branch);
                    Count("debit note", true);
                    break;
                case 8 or 9 or 10:
                    var paid = await pharmacy.Owner.PostAsync(pharmacy.PaymentsUrl(branch), Payment(supplier, amount, backdated ? day.AddDays(-random.Next(15)) : day, await ProposalAsync(supplier, branch, random.Next(3) == 0 ? 0 : amount)), key: NewKey());
                    if (paid.Status == 201) payments.Add((paid.Id, supplier, branch));
                    Count("payment", paid.Status == 201);
                    break;
                default:
                    if (payments.Count == 0) break;
                    var payment = payments[random.Next(payments.Count)];
                    var url = $"{pharmacy.PaymentsUrl(payment.Branch)}/{payment.Id}";
                    var left = (await pharmacy.Owner.GetAsync(url))["unallocatedAmount"].GetDecimal();
                    var allocations = await ProposalAsync(payment.Supplier, payment.Branch, left);
                    if (allocations.Length > 0)
                    {
                        Count("allocation", (await pharmacy.Owner.PostAsync($"{url}/allocations", new { allocations = Allocations(allocations) }, key: NewKey())).Status == 200);
                    }
                    else
                    {
                        Count("reversal", (await pharmacy.Owner.PostAsync($"{url}/reverse", new { reason = "The bank refused it" }, key: NewKey())).Status == 200);
                    }

                    break;
            }
        }

        async Task OpenAsync(Guid supplier, Guid branch, decimal amount, DateOnly asOf)
            => Count("opening", (await pharmacy.Owner.PostAsync($"/api/v1/branches/{branch}/suppliers/{supplier}/opening-balance", new { amount, asOfDate = asOf.Iso() }, key: NewKey())).Status == 201);

        void Count(string step, bool happened) => done[step] = done.GetValueOrDefault(step) + (happened ? 1 : 0);

        async Task<(Guid, decimal)[]> ProposalAsync(Guid supplier, Guid branch, decimal amount)
            => [.. (await pharmacy.Owner.GetAsync($"/api/v1/branches/{branch}/suppliers/{supplier}/open-invoices?amount={amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}"))["items"].EnumerateArray()
                .Select(i => (i.GetProperty("id").GetGuid(), i.GetProperty("proposedAmount").GetDecimal())).Where(i => i.Item2 > 0)];

        string Text(ApiResponse report) => string.Join("\n", Of(suppliers, report).Select(r => r.GetRawText()));
    }

    /// <summary>The test pharmacy is shared by the runs of this class, so each looks at its own suppliers.</summary>
    private static List<JsonElement> Of(List<Guid> suppliers, ApiResponse report) => [.. report.Items().Where(r => suppliers.Contains(Id(r)))];

    private static Guid Id(JsonElement row) => row.GetProperty("supplier").GetProperty("id").GetGuid();

    private async Task<ApiResponse> ReportAsync(Guid? branch, DateOnly? asOf)
    {
        var report = await pharmacy.Owner.GetAsync($"{(branch is null ? "/api/v1" : $"/api/v1/branches/{branch}")}/supplier-aging?pageSize=100{(asOf is null ? "" : $"&asOf={asOf.Value.Iso()}")}");
        report.Status.Should().Be(200, report.Text);
        return report;
    }

    /// <summary>RC-07, against the ledger itself.</summary>
    private async Task CheckAsync(ApiResponse report, List<Guid> suppliers, Guid? branch, DateOnly day)
    {
        await using var s = await pharmacy.Factory.Services.GetRequiredService<Db>().OpenAsync();
        var ledger = (await s.QueryAsync("SELECT supplier_id, sum(credit - debit) FROM procurement.supplier_ledger_entries WHERE business_date <= @d AND (@b::uuid IS NULL OR branch_id = @b) GROUP BY supplier_id",
            r => (r.GetGuid(0), r.GetDecimal(1)), ("d", day), ("b", branch))).ToDictionary(r => r.Item1, r => r.Item2);
        foreach (var row in Of(suppliers, report))
        {
            var figures = row.Numbers([Owed, .. Buckets, Credits, Balance]);
            (figures[..6].Sum() - figures[6]).Should().Be(figures[7]).And.Be(ledger[Id(row)]);
            figures[..7].Should().OnlyContain(f => f >= 0, row.GetRawText());
        }

        ledger.Where(l => l.Value != 0 && suppliers.Contains(l.Key)).Select(l => l.Key).Should().BeSubsetOf(report.Items().Select(Id));
    }

    /// <summary>The report of today against what the invoices and payments say is open now.</summary>
    private async Task CheckNowAsync(ApiResponse report, List<Guid> suppliers, Guid? branch, DateOnly today)
    {
        await using var s = await pharmacy.Factory.Services.GetRequiredService<Db>().OpenAsync();
        var open = await s.QueryAsync("SELECT supplier_id, due_date, outstanding_amount FROM procurement.supplier_invoices WHERE outstanding_amount > 0 AND (@b::uuid IS NULL OR branch_id = @b)",
            r => (Supplier: r.GetGuid(0), Late: today.DayNumber - r.GetFieldValue<DateOnly>(1).DayNumber, Amount: r.GetDecimal(2)), ("b", branch));
        var credit = (await s.QueryAsync("""
            SELECT supplier_id, sum(amount) FROM (
                SELECT supplier_id, branch_id, unallocated_amount AS amount FROM procurement.supplier_payments
                UNION ALL SELECT supplier_id, branch_id, debit FROM procurement.supplier_ledger_entries WHERE entry_type IN ('DebitNote', 'OpeningBalance')) AS c
            WHERE @b::uuid IS NULL OR branch_id = @b GROUP BY supplier_id
            """, r => (r.GetGuid(0), r.GetDecimal(1)), ("b", branch))).ToDictionary(r => r.Item1, r => r.Item2);
        foreach (var row in Of(suppliers, report))
        {
            var mine = open.Where(o => o.Supplier == Id(row)).ToList();
            decimal?[] expected = [Sum(int.MinValue, 0), Sum(1, 30), Sum(31, 60), Sum(61, 90), Sum(91, int.MaxValue), credit.GetValueOrDefault(Id(row))];
            row.Numbers([.. Buckets, Credits]).Should().Equal(expected);

            decimal Sum(int from, int to) => mine.Where(o => o.Late >= from && o.Late <= to).Sum(o => o.Amount);
        }
    }
}
