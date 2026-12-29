using System.Text.Json;
using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-24 (what suppliers take for a medicine) and US-05-23 (how well they deliver).</summary>
public sealed class SupplierAnalysisTests(TestPharmacy pharmacy) : PurchaseOrderTest(pharmacy)
{
    private string Performance { get; } = $"/api/v1/branches/{pharmacy.BranchId}/supplier-performance";

    private static string Prices(Guid medicine, string query = "") => $"/api/v1/medicines/{medicine}/supplier-prices{query}";

    private Task<ApiResponse> PostReceiptAsync(Guid receipt) => Keeper.PostAsync($"{Receipts}/{receipt}/post", key: Guid.NewGuid().ToString());

    private async Task<ApiResponse> DeliveredAsync(Guid supplier, Guid medicine, int packs, decimal cost, int bonus = 0, decimal discount = 0, Guid? order = null, bool post = true)
    {
        var draft = Ok(await Keeper.PostAsync(Receipts, new
        {
            supplierId = supplier, supplierDeliveryDate = Date(Today), purchaseOrderId = order, lines = new[] { Line(medicine, $"B{Guid.NewGuid():N}"[..12], paid: packs, bonus: bonus, cost: cost, discount: discount) },
        }), 201);
        return post ? Ok(await PostReceiptAsync(draft.Id)) : draft;
    }

    private async Task ReversedAsync(Guid receipt) => Ok(await Manager.PostAsync($"{Receipts}/{receipt}/reverse", new { reason = "Entered twice by mistake" }, key: Guid.NewGuid().ToString()));

    private async Task<Guid> OrderedAsync(Guid supplier, Guid medicine, int packs, decimal cost, DateOnly? expected = null, bool approve = true)
    {
        var order = Ok(await CreateAsync(Order(supplier, Ordered(medicine, packs, cost))), 201).Id;
        if (approve)
        {
            Ok(await DoAsync(order, "submit", Keeper));
            Ok(await DoAsync(order, "approve"));
        }

        if (expected is { } date) // a date in the past cannot be typed any more
        {
            await Pharmacy.ExecuteAsync("UPDATE procurement.purchase_orders SET expected_delivery_date = @d WHERE id = @id", ("d", date), ("id", order));
        }

        return order;
    }

    private static JsonElement Of(ApiResponse list, Guid supplier) => Ok(list)["items"].EnumerateArray().Single(i => i.GetProperty("supplier").GetProperty("id").GetGuid() == supplier);

    private static decimal? Number(JsonElement row, string name) => row.GetProperty(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDecimal() : null;

    [Fact] // US-05-24-AC1, AC2, TS-05-101, TS-05-102: the numbers of the criterion
    public async Task Prices_of_posted_receipts_are_compared()
    {
        var (s1, s2, medicine) = (await SupplierAsync(), await SupplierAsync(), await MedicineAsync(10));
        var empty = Ok(await Keeper.GetAsync(Prices(medicine)));
        empty["items"].GetArrayLength().Should().Be(0, "nothing is guessed");
        await DeliveredAsync(s1, medicine, 10, 100m);
        await DeliveredAsync(s1, medicine, 20, 120m);
        await DeliveredAsync(s2, medicine, 5, 90m);
        await DeliveredAsync(s2, medicine, 5, 1m, post: false);
        await ReversedAsync((await DeliveredAsync(s2, medicine, 50, 2m)).Id);
        await DeliveredAsync(s2, await MedicineAsync(10), 5, 3m);

        var list = await Keeper.GetAsync(Prices(medicine, $"?branchId={Pharmacy.BranchId}&from={Date(Today)}&to={Date(Today)}"));

        list["items"].EnumerateArray().Select(i => i.GetProperty("supplier").GetProperty("id").GetGuid()).Should().Equal([s2, s1], "the cheapest first");
        var price = Of(list, s1).GetProperty("price");
        (Number(price, "averagePackPrice"), Number(price, "unitCost"), Number(price, "bonusRatio"), Number(price, "receiptCount")).Should().Be((113.33m, 11.3333m, 0m, 2m));
        (Number(price, "lastPackPrice"), Number(price, "lowestPackPrice"), Number(price, "highestPackPrice")).Should().Be((120m, 100m, 120m));
        price = Of(list, s2).GetProperty("price");
        (Number(price, "averagePackPrice"), Number(price, "receiptCount")).Should().Be((90m, 1m));
        Ok(await Keeper.GetAsync(Prices(medicine, $"?to={Date(Today.AddDays(-1))}")))["items"].GetArrayLength().Should().Be(0);
    }

    [Fact] // US-05-24-AC1, FR-05-054: discount, bonus, and a posted invoice with another price; a cancelled one does not count
    public async Task Discount_bonus_and_the_invoice_decide_what_a_pack_costs()
    {
        var (supplier, medicine) = (await SupplierAsync(), await MedicineAsync(10));
        var receipt = await DeliveredAsync(supplier, medicine, 10, 110m, bonus: 1, discount: 10);
        var price = Of(await Keeper.GetAsync(Prices(medicine)), supplier).GetProperty("price");
        (Number(price, "averagePackPrice"), Number(price, "unitCost"), Number(price, "bonusRatio")).Should().Be((99m, 9m, 0.1m), "990 for 110 units");

        var invoices = $"/api/v1/branches/{Pharmacy.BranchId}/supplier-invoices";
        var invoice = Ok(await Pharmacy.Owner.PostAsync(invoices, new
        {
            supplierId = supplier, supplierInvoiceNumber = $"INV-{Guid.NewGuid():N}"[..20], invoiceDate = Date(Today), supplierStatedTotal = 440m,
            lines = new[] { new { goodsReceiptLineId = Lines(receipt)[0].GetProperty("id").GetGuid(), invoicedPacks = 4, unitCostPerPack = 110m } },
        }), 201);
        price = Of(await Keeper.GetAsync(Prices(medicine)), supplier).GetProperty("price");
        Number(price, "averagePackPrice").Should().Be(99m, "a draft invoice does not count");

        Ok(await Pharmacy.Owner.PostAsync($"{invoices}/{invoice.Id}/post", new { varianceReason = "The discount was not given" }, key: Guid.NewGuid().ToString()));
        price = Of(await Keeper.GetAsync(Prices(medicine)), supplier).GetProperty("price");
        (Number(price, "averagePackPrice"), Number(price, "unitCost")).Should().Be((103.4m, 9.4m), "4 packs for 440 and 6 for 594");

        Ok(await Pharmacy.Owner.PostAsync($"{invoices}/{invoice.Id}/cancel", new { reason = "Entered with a wrong price" }, key: Guid.NewGuid().ToString()));
        Number(Of(await Keeper.GetAsync(Prices(medicine)), supplier).GetProperty("price"), "averagePackPrice").Should().Be(99m);
    }

    [Fact] // US-05-23-AC1, AC2, TS-05-097, TS-05-098: the numbers of the criterion
    public async Task Delivery_fill_price_and_returns_are_measured()
    {
        var (s1, medicine) = (await SupplierAsync(), await MedicineAsync(10));
        var late = await OrderedAsync(s1, medicine, 10, 80m, Today.AddDays(-2));
        var punctual = await OrderedAsync(s1, medicine, 10, 100m, Today);
        await DeliveredAsync(s1, medicine, 8, 100m, order: late);
        await ReversedAsync((await DeliveredAsync(s1, medicine, 2, 500m, order: late)).Id);
        await DeliveredAsync(s1, medicine, 10, 100m, order: punctual);
        await OrderedAsync(s1, medicine, 1000, 100m, Today.AddDays(5)); // still on its way
        await OrderedAsync(s1, medicine, 1000, 100m, approve: false);
        Ok(await DoAsync(await OrderedAsync(s1, medicine, 1000, 100m, Today.AddDays(-9)), "cancel", body: new { reason = Reason }));
        var returns = $"/api/v1/branches/{Pharmacy.BranchId}/supplier-returns";
        object back = new { supplierId = s1, reasonCode = "Damaged", lines = new[] { new { medicineId = medicine, quantity = 9 } } };
        var returned = Ok(await Keeper.PostAsync(returns, back, key: Guid.NewGuid().ToString()), 201);
        Ok(await Manager.PostAsync($"{returns}/{returned.Id}/post", key: Guid.NewGuid().ToString()))["totalValue"].GetDecimal().Should().Be(90.00m);
        Ok(await Keeper.PostAsync(returns, back, key: Guid.NewGuid().ToString()), 201); // a draft does not count

        foreach (var list in new[] { await Keeper.GetAsync(Performance), await Keeper.GetAsync($"/api/v1/suppliers/{s1}/performance?branchId={Pharmacy.BranchId}") })
        {
            var row = Of(list, s1);
            (Number(row, "datedOrders"), Number(row, "onTimeOrders"), Number(row, "onTimePercent")).Should().Be((2m, 1m, 50.0m));
            (Number(row, "orderedPacks"), Number(row, "receivedPacks"), Number(row, "fillRatePercent")).Should().Be((20m, 18m, 90.0m));
            (Number(row, "receiptCount"), Number(row, "returnRatePercent")).Should().Be((2m, 5.0m), "90 of 1,800");
            Number(row, "priceVariancePercent").Should().Be(9.8m, "8 packs for 20 more than the 80 of the order: 160 of 1,640");
        }
    }

    [Fact] // US-05-23-AC1: an order that never came lowers the fill rate, and more than ordered does not raise it
    public async Task An_overdue_order_counts_as_not_delivered()
    {
        var (supplier, medicine) = (await SupplierAsync(), await MedicineAsync(10));
        await WithAsync("/api/v1/settings/organization", "OverReceiptTolerancePercent", "20.00", "0.00", async () =>
        {
            await DeliveredAsync(supplier, medicine, 12, 10m, order: await OrderedAsync(supplier, medicine, 10, 10m, Today));
        });
        await OrderedAsync(supplier, medicine, 10, 10m, Today.AddDays(-1));
        var row = Of(await Keeper.GetAsync(Performance), supplier);
        (Number(row, "receivedPacks"), Number(row, "orderedPacks"), Number(row, "fillRatePercent"), Number(row, "onTimePercent")).Should().Be((10m, 20m, 50m, 100m), "nothing came of the second order, so nothing came late");
    }

    [Fact] // US-05-23-AC2, TS-05-098
    public async Task Without_deliveries_rates_are_missing_and_wrong_periods_are_refused()
    {
        var supplier = await SupplierAsync();
        var row = Of(await Keeper.GetAsync($"/api/v1/suppliers/{supplier}/performance"), supplier);
        (Number(row, "receiptCount"), Number(row, "onTimePercent"), Number(row, "fillRatePercent"), Number(row, "priceVariancePercent"), Number(row, "returnRatePercent")).Should().Be((0m, null, null, null, null));
        Ok(await Keeper.GetAsync(Performance))["items"].EnumerateArray().Should().NotContain(i => i.GetProperty("supplier").GetProperty("id").GetGuid() == supplier);
        (await Keeper.GetAsync($"{Performance}?from=2026-02-01&to=2026-01-31")).FieldError("from").Should().Be("COMMON.OUT_OF_RANGE");
        (await Keeper.GetAsync($"{Performance}?from=2024-01-01&to=2026-01-31")).FieldError("from").Should().Be("COMMON.OUT_OF_RANGE");
        Refused(await Keeper.GetAsync($"/api/v1/suppliers/{Guid.NewGuid()}/performance"), 404, "COMMON.NOT_FOUND");
        Refused(await Keeper.GetAsync(Prices(Guid.NewGuid())), 404, "COMMON.NOT_FOUND");
    }

    [Fact] // US-05-23-AC3, US-05-24-AC3, TS-05-099, TS-05-103 (CS-07); another pharmacy (AC4): OtherOrganizationTests
    public async Task Another_branch_and_costs_need_their_permissions()
    {
        var medicine = await MedicineAsync(10);
        var pharmacist = await Pharmacy.UserAsync("PHARMACIST");
        foreach (var url in new[] { $"/api/v1/suppliers/{Supplier}/performance", Prices(medicine) })
        {
            Refused(await pharmacist.GetAsync(url), 403, "IDENTITY.PERMISSION_DENIED");
            Refused(await Keeper.GetAsync($"{url}?branchId={Pharmacy.OtherBranchId}"), 403, "IDENTITY.BRANCH_ACCESS_DENIED");
            Refused(await Keeper.GetAsync($"{url}?branchId={Guid.NewGuid()}"), 404, "ORG.BRANCH_NOT_FOUND");
        }

        // Without a branch a user sees the own branches only.
        var other = await Pharmacy.UserAsync("INVENTORY", branches: Pharmacy.OtherBranchId);
        await DeliveredAsync(Supplier, medicine, 1, 10m);
        Ok(await other.GetAsync(Prices(medicine)))["items"].GetArrayLength().Should().Be(0);
        Ok(await Manager.GetAsync(Prices(medicine)))["items"].GetArrayLength().Should().Be(1);

        await using var host = Pharmacy.Factory.Without("catalog.costs.read");
        using var client = await host.ClientAsync(Pharmacy);
        using var refused = await client.GetAsync(new Uri(Prices(medicine), UriKind.Relative));
        ((int)refused.StatusCode).Should().Be(403);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("IDENTITY.PERMISSION_DENIED");
    }
}
