using System.Globalization;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Receipts, reprints and the sales history (US-06-16, US-06-17, US-06-18). Permission and branch checks: AuthorizationTests.</summary>
public sealed class SaleHistoryTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    public Task InitializeAsync() => pharmacy.PricesIncludeTaxAsync(false);

    public Task DisposeAsync() => pharmacy.AssertSalesAsync();

    private static Task<ApiResponse> PrintAsync(TestUser user, Guid sale, object? input = null, string? key = null)
        => user.PostAsync(user.Pharmacy.Url($"/{sale}/prints"), input ?? new { }, key: key ?? CashDrawer.NewKey());

    [Fact] // US-06-16-AC1, AC2, AC3 (data), TS-06-095 … TS-06-097
    public async Task A_receipt_has_everything_as_it_was_when_the_sale_was_completed()
    {
        var drawer = await pharmacy.DrawerAsync();
        var settings = $"/api/v1/branches/{pharmacy.BranchId}/settings";
        await pharmacy.SetAsync(settings, "ReceiptFooterEn", "Thank you");
        var (taxed, free) = (await pharmacy.InStockAsync(100, taxCategoryId: await pharmacy.TaxAsync(14)), await pharmacy.InStockAsync(100, taxCategoryId: await pharmacy.TaxAsync(0)));
        var sold = Completed(await drawer.SellAsync(32.8m, [Line(taxed, 2), Line(free)], [Card(12.8m, "REF0A1B2C3D4", "4242"), Cash(50)]));
        var name = sold["lines"][0].GetProperty("medicineNameEn").GetString();
        await pharmacy.ExecuteAsync("""
            UPDATE catalog.medicines SET trade_name_en = 'Renamed' WHERE id = @m;
            UPDATE catalog.medicine_prices SET pack_price = 99 WHERE medicine_id = @m;
            UPDATE org.organizations SET name = 'اسم جديد', phone = '0100'
            """, ("m", taxed));

        var original = await PrintAsync(drawer.User, sold.Id);
        original.Status.Should().Be(201, original.Text);
        (original["copyNumber"].GetInt32(), original["isCopy"].GetBoolean(), original["format"].GetString(), original["language"].GetString(), original["timeZone"].GetString())
            .Should().Be((0, false, "Thermal80mm", "ar", "Africa/Cairo"), "these are the branch settings");
        original["seller"].GetProperty("nameAr").GetString().Should().Be("صيدلية النور");
        original["seller"].GetProperty("branchNameAr").GetString().Should().Be("الفرع الرئيسي");
        var sale = original["sale"];
        (sale.GetProperty("lines")[0].GetProperty("medicineNameEn").GetString(), sale.GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal()).Should().Be((name, 10));
        (sale.GetProperty("totalAmount").GetDecimal(), sale.GetProperty("changeAmount").GetDecimal()).Should().Be((32.8m, 30));
        sale.GetProperty("payments")[0].GetProperty("terminalReference").GetString().Should().Be("C3D4", "the reference is masked");
        original["taxes"].EnumerateArray().Select(t => (t.GetProperty("ratePercent").GetDecimal(), t.GetProperty("netAmount").GetDecimal(), t.GetProperty("taxAmount").GetDecimal())).Should().Equal((14, 20, 2.8m), (0, 10, 0));
        original.Text.Should().NotContainAny("cogs", "unitCost", "costAmount");

        var a4 = await PrintAsync(drawer.User, sold.Id, new { format = "A4", language = "en" });
        (a4["format"].GetString(), a4["footer"].GetString(), a4["copyNumber"].GetInt32(), a4["isCopy"].GetBoolean()).Should().Be(("A4", "Thank you", 1, true));
    }

    [Fact] // US-02-07-AC5, TS-02-040
    public async Task A_later_change_of_the_tax_mode_does_not_touch_a_completed_sale()
    {
        await pharmacy.PricesIncludeTaxAsync(true);
        var drawer = await pharmacy.DrawerAsync();
        var medicine = await pharmacy.InStockAsync(100, packPrice: 11.4m, taxCategoryId: await pharmacy.TaxAsync(14));
        var sold = await drawer.SoldAsync(11.4m, Line(medicine));
        var original = await PrintAsync(drawer.User, sold.Id);
        original["taxes"].EnumerateArray().Select(t => (t.GetProperty("netAmount").GetDecimal(), t.GetProperty("taxAmount").GetDecimal())).Should().Equal((10, 1.4m));
        var before = await drawer.User.GetAsync(pharmacy.Url($"/{sold.Id}"));

        await pharmacy.PricesIncludeTaxAsync(false);

        (await drawer.User.GetAsync(pharmacy.Url($"/{sold.Id}"))).Text.Should().Be(before.Text);
        var copy = await PrintAsync(drawer.User, sold.Id);
        copy["isCopy"].GetBoolean().Should().BeTrue();
        foreach (var part in new[] { "sale", "taxes" })
        {
            copy[part].GetRawText().Should().Be(original[part].GetRawText(), part);
        }

        await drawer.SoldAsync(13, Line(medicine)); // 11.40 and 14%: the new mode does apply to new sales
    }

    [Fact] // US-06-17-AC1, AC2, AC3, TS-06-100, TS-06-101, TS-06-102
    public async Task Copies_are_numbered_audited_and_printed_once_per_key()
    {
        var drawer = await pharmacy.DrawerAsync();
        var sale = (await drawer.SoldAsync(10, Line(await pharmacy.InStockAsync(10)))).Id;
        await PrintAsync(drawer.User, sale);
        (await pharmacy.AuditCountAsync("SALES.RECEIPT_REPRINTED", sale)).Should().Be(0, "the original is not a reprint");

        var copies = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PrintAsync(pharmacy.Owner, sale)));
        copies.Select(c => c["copyNumber"].GetInt32()).Order().Should().Equal(1, 2, 3, 4, 5);

        var key = CashDrawer.NewKey();
        var first = await PrintAsync(drawer.User, sale, key: key);
        (await PrintAsync(drawer.User, sale, key: key)).Text.Should().Be(first.Text);

        (await pharmacy.AuditCountAsync("SALES.RECEIPT_REPRINTED", sale)).Should().Be(6);
        var prints = (await drawer.User.GetAsync(pharmacy.Url($"/{sale}")))["prints"].EnumerateArray().ToList();
        prints.Select(p => p.GetProperty("copyNumber").GetInt32()).Should().Equal(0, 1, 2, 3, 4, 5, 6);
        prints[1].GetProperty("printedBy").GetGuid().Should().Be(pharmacy.OwnerId);
    }

    [Fact] // US-06-16-AC4, TS-06-098
    public async Task A_voided_sale_is_always_printed_as_a_copy()
    {
        var drawer = await pharmacy.DrawerAsync();
        var sale = (await drawer.SoldAsync(10, Line(await pharmacy.InStockAsync(10)))).Id;
        (await pharmacy.Owner.PostAsync(pharmacy.Url($"/{sale}/void"), new { reason = "Wrong customer" }, key: CashDrawer.NewKey())).Status.Should().Be(200);

        var printed = await PrintAsync(drawer.User, sale);

        printed["isCopy"].GetBoolean().Should().BeTrue();
        printed["sale"].GetProperty("void").GetProperty("reason").GetString().Should().Be("Wrong customer");
    }

    [Fact] // US-06-16 and US-06-17 error scenarios
    public async Task Wrong_print_requests_are_refused()
    {
        var drawer = await pharmacy.DrawerAsync();
        var sale = (await drawer.SoldAsync(10, Line(await pharmacy.InStockAsync(10)))).Id;

        var wrong = await PrintAsync(drawer.User, sale, new { format = "A5", language = "fr" });
        (wrong.FieldError("format"), wrong.FieldError("language")).Should().Be(("COMMON.VALUE_INVALID", "COMMON.VALUE_INVALID"));
        (await PrintAsync(drawer.User, Guid.NewGuid())).Code.Should().Be("COMMON.NOT_FOUND");
        (await drawer.User.PostAsync(pharmacy.Url($"/{sale}/prints"), new { })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        (await pharmacy.Owner.PostAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/sales/{sale}/prints", new { }, key: CashDrawer.NewKey())).Status.Should().Be(404);
    }

    [Fact] // US-06-18-AC1, AC2, TS-06-104, TS-06-105
    public async Task The_history_is_filtered_sorted_and_paged()
    {
        var (first, second) = (await pharmacy.DrawerAsync(), await pharmacy.DrawerAsync());
        var (a, b) = (await pharmacy.InStockAsync(1000), await pharmacy.InStockAsync(1000));
        var small = await first.SoldAsync(10, Line(a));
        var card = Completed(await first.SellAsync(40, [Line(a), Line(b, 3)], [Card(40)]));
        var both = Completed(await second.SellAsync(20, [Line(b, 2)], [Card(5), Cash(15)]));
        var today = small["businessDate"].GetString();

        // Every filter is limited to these two cashiers, because other tests sell too.
        (await FindAsync($"cashierUserId={first.User.Id}")).Should().Equal(card.Id, small.Id);
        (await FindAsync($"cashierUserId={first.User.Id}&sort=completedAt")).Should().Equal(small.Id, card.Id);
        (await FindAsync($"cashierUserId={first.User.Id}&sort=totalAmount&pageSize=1&page=2")).Should().Equal(card.Id);
        (await FindAsync($"cashierUserId={first.User.Id}&paymentMethod=Card")).Should().Equal(card.Id);
        (await FindAsync($"cashierUserId={second.User.Id}&paymentMethod=Cash&from={today}&to={today}&status=Completed")).Should().Equal(both.Id);
        (await FindAsync($"medicineId={b}")).Should().Equal(both.Id, card.Id);
        (await FindAsync($"medicineId={b}&minTotal=20.01&maxTotal=40")).Should().Equal(card.Id);
        (await FindAsync($"medicineId={b}&status=Voided")).Should().BeEmpty();
        var number = card["invoiceNumber"].GetString()!;
        (await FindAsync($"invoiceNumber={number.ToLowerInvariant()}")).Should().Equal(card.Id);
        (await FindAsync($"invoiceNumber={number[^6..]}")).Should().Equal(card.Id);

        var page = await pharmacy.Owner.GetAsync(pharmacy.Url($"?cashierUserId={second.User.Id}"));
        page["totalCount"].GetInt32().Should().Be(1);
        page["items"][0].GetProperty("paymentMethods").EnumerateArray().Select(m => m.GetString()).Should().Equal("Card", "Cash");

        async Task<Guid[]> FindAsync(string query)
        {
            var found = await first.User.GetAsync(pharmacy.Url("?" + query));
            found.Status.Should().Be(200, found.Text);
            return [.. found["items"].EnumerateArray().Select(s => s.GetProperty("id").GetGuid())];
        }
    }

    [Fact] // US-06-18-AC4, VR-06-043, TS-06-107
    public async Task Wrong_filters_are_refused()
    {
        var accountant = await pharmacy.UserAsync(SystemRoles.Accountant);
        var today = DateOnly.Parse((await (await pharmacy.DrawerAsync()).SoldAsync(10, Line(await pharmacy.InStockAsync(10))))["businessDate"].GetString()!, CultureInfo.InvariantCulture);
        foreach (var (query, field) in new[]
        {
            ("from=2025-01-01&to=2026-01-02", "from"), ("from=2020-01-01", "from"), ("from=2026-01-02&to=2026-01-01", "from"), ("pageSize=101", "page"), ("status=Open", "status"),
            ("paymentMethod=Cheque", "paymentMethod"), ("minTotal=2&maxTotal=1", "minTotal"), ("sort=cashier", "sort"),
        })
        {
            (await accountant.GetAsync(pharmacy.Url("?" + query))).FieldError(field).Should().NotBeNull(query);
        }

        (await accountant.GetAsync(pharmacy.Url($"?from={today.AddDays(-365).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}"))).Status.Should().Be(200, "366 days are allowed");
    }
}
