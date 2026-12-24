using System.Text.Json;
using FluentAssertions;
using Npgsql;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Completing a sale: prices, payments, stock, cash and costs (US-06-12, US-06-13, US-06-19). Failures and parallel sales: SaleSafetyTests.</summary>
public sealed class SaleCompletionTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    public override Task InitializeAsync() => Pharmacy.PricesIncludeTaxAsync(false);

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await base.DisposeAsync();
    }

    private static decimal[] Column(JsonElement lines, string name) => [.. lines.EnumerateArray().Select(l => l.GetProperty(name).GetDecimal())];

    [Fact] // US-06-12-AC1, AC2, US-06-07-AC2, US-06-13-AC2, US-06-19-AC1, AC2, AC4, TS-06-065, TS-06-066, TS-06-075, TS-06-110, TS-06-111, TS-06-113: SPEC-06 §7.2
    public async Task The_worked_example_is_sold()
    {
        var (drawer, manager, cartId) = (await Pharmacy.DrawerAsync(), await Pharmacy.UserAsync(SystemRoles.Manager), Guid.CreateVersion7());
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var (exempt, taxed) = (await Pharmacy.TaxAsync(0), await Pharmacy.TaxAsync(14, "VAT14"));
        var a = await Pharmacy.InStockAsync(0, 10, 85.5m, exempt);
        var expired = await Pharmacy.BatchAsync(a, 30, today.AddDays(-1));
        var b1 = await Pharmacy.BatchAsync(a, 12, today.AddDays(100), 6.25m);
        var b2 = await Pharmacy.BatchAsync(a, 50, today.AddDays(200), 6.5m);
        var (b, c) = (await Pharmacy.InStockAsync(20, 20, 120, taxed), await Pharmacy.InStockAsync(50, 10, 12.345m, taxed));
        var overrideId = await drawer.User.GrantAsync(manager, cartId, 10);

        var sold = Completed(await drawer.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = drawer.Id, cartId, overrideId, approvedDiscountPercent = 10,
            lines = new[] { Line(a, 2, discount: Percent(10)), Line(b, 7, "BaseUnit"), Line(c, 5) },
            invoiceDiscount = new { type = "Amount", value = 10 },
            payments = new[] { Card(100, cardLast4: "4242"), Cash(200) },
            expectedTotal = 261.59m,
        }, key: CashDrawer.NewKey()));

        sold["invoiceNumber"].GetString().Should().MatchRegex($"^CAI01-INV-{today.Year}-[0-9]{{6}}$");
        (sold["status"].GetString(), sold["totalAmount"].GetDecimal(), sold["changeAmount"].GetDecimal(), sold["taxAmount"].GetDecimal()).Should().Be(("Completed", 261.59m, 38.41m, 13.96m));
        Column(sold["lines"], "netAmount").Should().Equal(147.93m, 40.37m, 59.33m);
        sold["lines"][1].GetProperty("taxCategoryCode").GetString().Should().Be("VAT14");
        sold["lines"][0].GetProperty("batches").EnumerateArray().Select(x => (x.GetProperty("batchId").GetGuid(), x.GetProperty("quantityBaseUnits").GetInt32())).Should().Equal((b1, 12), (b2, 8));
        Column(sold["payments"], "amount").Should().Equal(100, 161.59m);
        sold["payments"][0].GetProperty("cardLast4").GetString().Should().Be("4242");
        (await drawer.LedgerSumAsync()).Should().Be(161.59m);
        ((await Pharmacy.BalanceAsync(expired)).OnHand, (await Pharmacy.BalanceAsync(b1)).OnHand, (await Pharmacy.BalanceAsync(b2)).OnHand).Should().Be((30, 0, 42));

        // The approval is used up by this sale, and the audit log tells who asked, who approved, how much and why.
        (await Pharmacy.ScalarAsync<Guid>("SELECT consumed_by_document_id FROM identity.manager_overrides WHERE id = @id", ("id", overrideId))).Should().Be(sold.Id);
        (await Pharmacy.AuditCountAsync("SALES.SALE_COMPLETED", sold.Id)).Should().Be(1);
        var approval = JsonSerializer.Deserialize<JsonElement>(await Pharmacy.ScalarAsync<string>(
            "SELECT after_json::text FROM platform.audit_logs WHERE action = 'SALES.DISCOUNT_OVERRIDE_APPROVED' AND entity_id = @id", ("id", sold.Id)));
        (approval.GetProperty("discountPercent").GetDecimal(), approval.GetProperty("requestedBy").GetGuid(), approval.GetProperty("approvedBy").GetGuid(), approval.GetProperty("reason").GetString())
            .Should().Be((10, drawer.User.Id, manager.Id, "Loyal customer"));

        // The cost is the one of that day and visible only with the permission.
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET unit_cost = 6.4 WHERE id = @id", ("id", b1));
        var costs = await manager.GetAsync(Pharmacy.Url($"/{sold.Id}?include=costs"));
        (costs["lines"][0].GetProperty("cogs").GetDecimal(), costs["lines"][0].GetProperty("grossProfit").GetDecimal()).Should().Be((127, 20.93m));
        costs["cogs"].GetDecimal().Should().Be(127 + 3.5m + 25);
        costs["grossProfit"].GetDecimal().Should().Be(247.63m - 155.5m);
        var plain = await drawer.User.GetAsync(Pharmacy.Url($"/{sold.Id}"));
        plain.Status.Should().Be(200);
        (sold.Text + plain.Text).Should().NotContainAny("cogs", "grossProfit", "unitCost", "costAmount");
        (await drawer.User.GetAsync(Pharmacy.Url($"/{sold.Id}?include=costs"))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await Pharmacy.Owner.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/sales/{sold.Id}")).Code.Should().Be("COMMON.NOT_FOUND", "the sale belongs to another branch");
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET unit_cost = 6.25 WHERE id = @id", ("id", b1));
    }

    [Fact] // US-06-12-AC3, TS-06-067 (CS-02)
    public async Task Expired_quarantined_and_soon_expiring_stock_is_never_sold()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        await Pharmacy.SetAsync($"/api/v1/branches/{Pharmacy.BranchId}/settings", "DoNotSellWindowDays", 30);
        foreach (var (expiry, quarantined) in new[] { (today, false), (today.AddDays(30), false), (today.AddDays(300), true) })
        {
            var medicine = await Pharmacy.InStockAsync(0);
            await Pharmacy.BatchAsync(medicine, 50, expiry, quarantined: quarantined);

            var refused = await Pharmacy.RefusedAsync(409, "INVENTORY.INSUFFICIENT_STOCK", () => drawer.SellAsync(10, [Line(medicine)]));

            refused["shortages"][0].GetProperty("sellable").GetInt32().Should().Be(0);
        }

        await Pharmacy.SetAsync($"/api/v1/branches/{Pharmacy.BranchId}/settings", "DoNotSellWindowDays", 0);
    }

    [Fact] // US-06-12-AC4, TS-06-068
    public async Task A_changed_price_is_refused_with_the_new_quote()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var medicine = await Pharmacy.InStockAsync(100);
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicine_prices SET pack_price = 10.5 WHERE medicine_id = @m", ("m", medicine));

        var refused = await Pharmacy.RefusedAsync(409, "SALES.PRICE_MISMATCH", () => drawer.SellAsync(20, [Line(medicine, 2)]));

        refused["quote"].GetProperty("totalAmount").GetDecimal().Should().Be(21);
        refused["quote"].GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal().Should().Be(10.5m);
        await drawer.SoldAsync(21, Line(medicine, 2));
    }

    [Fact] // US-06-12-AC5, TS-06-069, BR-06-033: the quote shows the split before the payment
    public async Task Batches_with_their_own_price_split_the_line()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await Pharmacy.InStockAsync(0, 10, 90);
        await Pharmacy.BatchAsync(medicine, 20, today.AddDays(100), price: 95);
        await Pharmacy.BatchAsync(medicine, 50, today.AddDays(200));

        var quote = await drawer.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/pos/quote", new { lines = new[] { Line(medicine, 30, "BaseUnit") } });
        var sold = await drawer.SoldAsync(quote["totalAmount"].GetDecimal(), Line(medicine, 30, "BaseUnit"));

        foreach (var answer in new[] { quote, sold })
        {
            Column(answer["lines"], "quantity").Should().Equal(20, 10);
            Column(answer["lines"], "unitPrice").Should().Equal(9.5m, 9);
            Column(answer["lines"], "cartLine").Should().Equal(0, 0);
        }
    }

    [Fact] // BR-06-033: the first batch ends in the middle of the second pack
    public async Task A_pack_from_two_batches_with_different_prices_is_sold_in_base_units()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await Pharmacy.InStockAsync(0, 3, 10);
        await Pharmacy.BatchAsync(medicine, 4, today.AddDays(100), price: 11);
        await Pharmacy.BatchAsync(medicine, 50, today.AddDays(200));

        // 4 units at 11/3 are 14.67 and 5 units at 10/3 are 16.67.
        var sold = await drawer.SoldAsync(31.34m, Line(medicine, 3));

        sold["lines"].EnumerateArray().Select(l => l.GetProperty("unit").GetString()).Should().Equal("BaseUnit", "BaseUnit");
        Column(sold["lines"], "quantityBaseUnits").Should().Equal(4, 5);
        Column(sold["lines"], "grossAmount").Should().Equal(14.67m, 16.67m);
    }

    [Fact] // US-06-12-AC6, TS-06-070, VR-06-022
    public async Task Only_the_owner_sells_into_an_open_session()
    {
        var (drawer, other) = (await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync());
        var medicine = await Pharmacy.InStockAsync(100);

        await Pharmacy.RefusedAsync(403, "SALES.CASH_SESSION_NOT_OWNED", () => drawer.SellAsync(10, [Line(medicine)], by: other.User));
        (await drawer.CloseAsync(0)).Status.Should().Be(200);
        await Pharmacy.RefusedAsync(409, "SALES.CASH_SESSION_NOT_OPEN", () => drawer.SellAsync(10, [Line(medicine)]));
    }

    [Fact] // US-06-13-AC3, AC4, TS-06-076, TS-06-077 (CS-09)
    public async Task Wrong_payments_leave_nothing()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var medicine = await Pharmacy.InStockAsync(100);
        Task<ApiResponse> Pay(params object[] payments) => drawer.SellAsync(10, [Line(medicine)], payments);

        await Pharmacy.RefusedAsync(422, "SALES.PAYMENT_INSUFFICIENT", () => Pay(Card(4), Cash(5.99m)));
        await Pharmacy.RefusedAsync(422, "SALES.PAYMENT_INSUFFICIENT", () => Pay());
        await Pharmacy.RefusedAsync(422, "SALES.PAYMENT_EXCEEDS_TOTAL", () => Pay(Card(10.01m)));
        await Pharmacy.RefusedAsync(422, "SALES.CARD_REFERENCE_REQUIRED", () => Pay(Card(10, null)));
        await Pharmacy.RefusedAsync(400, "COMMON.VALIDATION_FAILED", () => Pay(Cash(5), Cash(5)));
    }

    [Fact] // BR-G-21, BR-G-22, US-06-26-AC3, AC4, US-08-13-AC1, AC3, AC4, TS-08-074, TS-08-076, TS-08-077, TS-06-156 (CS-13)
    public async Task Prescription_medicines_are_refused_without_a_prescription()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var (free, rxOnly, controlled) = (await Pharmacy.InStockAsync(10), await Pharmacy.InStockAsync(100, prescriptionClass: "PrescriptionOnly"), await Pharmacy.InStockAsync(100, prescriptionClass: "Controlled"));

        var refused = await Pharmacy.RefusedAsync(422, "SALES.PRESCRIPTION_REQUIRED", () => pharmacist.SellAsync(20, [Line(free), Line(rxOnly)]));
        refused["errors"].EnumerateObject().Select(e => e.Name).Should().Equal("lines[1].prescriptionItemId");
        refused.LineError(1).Should().Be("PRESCRIPTIONS.PRESCRIPTION_REQUIRED");
        await Pharmacy.RefusedAsync(403, "SALES.CONTROLLED_DISPENSE_FORBIDDEN", () => pharmacist.SellAsync(10, [Line(controlled)]));
        var quote = await pharmacist.User.PostAsync($"/api/v1/branches/{Pharmacy.BranchId}/pos/quote", new { lines = new[] { Line(rxOnly) } });
        quote["warnings"].EnumerateArray().Select(w => w.GetString()).Should().Equal(["SALES.PRESCRIPTION_REQUIRED"], "the cashier knows before taking the money");

        await Pharmacy.SetAsync("/api/v1/settings/organization", "EnforcePrescriptionForRxOnly", false);
        var sold = await pharmacist.SoldAsync(20, Line(rxOnly), Line(free));
        (await Pharmacy.AuditCountAsync("SALES.RX_ONLY_SOLD_WITHOUT_PRESCRIPTION", sold.Id)).Should().Be(1, "one entry per line without its prescription");
        (await Pharmacy.RefusedAsync(403, "SALES.CONTROLLED_DISPENSE_FORBIDDEN", () => pharmacist.SellAsync(10, [Line(controlled)])))
            .LineError(0).Should().Be("PRESCRIPTIONS.PRESCRIPTION_REQUIRED", "the setting does not apply to controlled medicines");
        await Pharmacy.SetAsync("/api/v1/settings/organization", "EnforcePrescriptionForRxOnly", true);
    }

    [Fact] // US-06-07-AC3, AC6, FR-06-015, FR-06-017
    public async Task A_discount_above_the_limit_needs_an_approval_and_a_reason()
    {
        var (drawer, cartId) = (await Pharmacy.DrawerAsync(), Guid.CreateVersion7());
        var medicine = await Pharmacy.InStockAsync(100);
        var overrideId = await drawer.User.GrantAsync(Pharmacy.Owner, cartId, 100, reason: null);
        Task<ApiResponse> Sell(Guid? approval, string? discountReason = null) => drawer.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = drawer.Id, cartId, overrideId = approval, approvedDiscountPercent = 100, discountReason, lines = new[] { Line(medicine, discount: Percent(100)) }, payments = Array.Empty<object>(), expectedTotal = 0,
        }, key: CashDrawer.NewKey());

        await Pharmacy.RefusedAsync(422, "SALES.DISCOUNT_LIMIT_EXCEEDED", () => Sell(null));
        var noReason = await Pharmacy.RefusedAsync(400, "COMMON.VALIDATION_FAILED", () => Sell(overrideId));
        noReason.FieldError("discountReason").Should().Be("SALES.REASON_REQUIRED");

        // US-06-12 edge case: a free sale has a number but no payment and no cash movement.
        var free = Completed(await Sell(overrideId, "Damaged box, given away"));
        (free["totalAmount"].GetDecimal(), free["payments"].GetArrayLength(), free["discountReason"].GetString()).Should().Be((0, 0, "Damaged box, given away"));
        await Pharmacy.RefusedAsync(422, "SALES.OVERRIDE_INVALID", () => Sell(overrideId, "Once more"));
    }

    [Fact] // US-06-12 edge case and AC7, TS-06-071: one medicine on two lines shares its stock
    public async Task Packs_and_base_units_of_one_medicine_are_counted_together_and_a_refused_sale_uses_no_number()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var medicine = await Pharmacy.InStockAsync(25);

        var first = await drawer.SoldAsync(10, Line(medicine));
        var refused = await Pharmacy.RefusedAsync(409, "INVENTORY.INSUFFICIENT_STOCK", () => drawer.SellAsync(16, [Line(medicine), Line(medicine, 6, "BaseUnit")]));
        refused["shortages"].EnumerateArray().Select(s => (s.GetProperty("lineKey").GetString(), s.GetProperty("requested").GetInt32(), s.GetProperty("sellable").GetInt32())).Should().Equal(("1", 6, 5));
        var second = await drawer.SoldAsync(15, Line(medicine), Line(medicine, 5, "BaseUnit"));

        second.Number().Should().Be(first.Number() + 1);
    }

    [Fact] // US-06-12 validation
    public async Task Incomplete_requests_are_refused()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var lines = new[] { Line(await Pharmacy.InStockAsync(10)) };

        var empty = await drawer.User.PostAsync(Pharmacy.Url(), new { lines }, key: CashDrawer.NewKey());
        (empty.FieldError("cashSessionId"), empty.FieldError("expectedTotal")).Should().Be(("COMMON.REQUIRED", "COMMON.REQUIRED"));
        (await drawer.SellAsync(10, [])).Code.Should().Be("SALES.EMPTY_SALE");
        (await drawer.SellAsync(10, [Line(Guid.NewGuid())])).Code.Should().Be("SALES.MEDICINE_NOT_SELLABLE");
        (await drawer.User.PostAsync(Pharmacy.Url(), new { lines })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
    }

    [Fact] // BR-06-016, BR-G-11, BR-G-34
    public async Task A_completed_sale_cannot_be_changed_in_the_database()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var sold = await drawer.SoldAsync(10, Line(await Pharmacy.InStockAsync(10)));

        foreach (var sql in new[]
        {
            "UPDATE sales.sales SET cashier_name = 'x' WHERE id = @id", "UPDATE sales.sales SET total_amount = 0, net_amount = 0, status = 'Returned' WHERE id = @id", "DELETE FROM sales.sales WHERE id = @id",
            "UPDATE sales.sale_lines SET unit_price = 1 WHERE sale_id = @id", "DELETE FROM sales.sale_lines WHERE sale_id = @id", "UPDATE sales.payments SET amount = 1 WHERE sale_id = @id",
            "UPDATE sales.sale_line_allocations SET unit_cost = 0 WHERE sale_line_id IN (SELECT id FROM sales.sale_lines WHERE sale_id = @id)", "TRUNCATE sales.payments",
        })
        {
            (await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync(sql, ("id", sold.Id))).Should().ThrowAsync<PostgresException>(sql)).Which.SqlState.Should().Be("23001", sql);
        }

        // A return may change its quantities and its status.
        Completed(await drawer.ReturnAsync(sold.Id, [sold.Back(10)]));
        await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync("UPDATE sales.sales SET status = 'Completed' WHERE id = @id", ("id", sold.Id))).Should().ThrowAsync<PostgresException>("a returned sale is final");
    }

    [Fact] // FR-06-009, FR-06-012: what the POS shows before the sale
    public async Task Quote_and_search_show_the_sellable_stock()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await Pharmacy.MedicineAsync(new { tradeNameEn = "Stockolin", packSize = 10, price = new { packPrice = 10 }, barcodes = new[] { new { code = "STOCKOLIN-1", format = "Internal" } } });
        await Pharmacy.BatchAsync(medicine.Id, 7, today.AddDays(90));
        await Pharmacy.BatchAsync(medicine.Id, 8, today.AddDays(120));
        await Pharmacy.BatchAsync(medicine.Id, 99, today);
        var pos = $"/api/v1/branches/{Pharmacy.BranchId}/pos";

        var found = (await Pharmacy.Owner.GetAsync($"{pos}/medicines/search?q=stockolin"))["items"][0];
        var scanned = await Pharmacy.Owner.GetAsync($"{pos}/medicines/by-barcode/STOCKOLIN-1");
        foreach (var shown in new[] { found, scanned.Body })
        {
            (shown.GetProperty("sellableQuantity").GetInt32(), shown.GetProperty("nearestExpiry").GetString()).Should().Be((15, today.AddDays(90).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        }

        var quote = await Pharmacy.Owner.PostAsync($"{pos}/quote", new { lines = new[] { Line(medicine.Id), Line(medicine.Id, 6, "BaseUnit") } });
        quote.Status.Should().Be(200, quote.Text);
        quote["totalAmount"].GetDecimal().Should().Be(16, "a line that is not in stock has the catalog price");
        quote["shortages"].EnumerateArray().Select(s => (s.GetProperty("cartLine").GetInt32(), s.GetProperty("requested").GetInt32(), s.GetProperty("sellable").GetInt32())).Should().Equal((1, 6, 5));
    }
}
