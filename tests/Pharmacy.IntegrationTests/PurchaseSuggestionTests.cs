using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Inventory.Infrastructure.Reordering;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-22: what to order, from reorder levels, stock and open orders.</summary>
public sealed class PurchaseSuggestionTests(TestPharmacy pharmacy) : PurchaseOrderTest(pharmacy)
{
    private string Suggestions { get; } = $"/api/v1/branches/{pharmacy.BranchId}/purchase-suggestions";

    /// <summary>A medicine in packs of 10 that is reordered at 60 up to 120, with this stock.</summary>
    private async Task<Guid> LeveledAsync(int stock = 0, int min = 60, int max = 120, object? overrides = null)
    {
        var medicine = (await Pharmacy.MedicineAsync(overrides ?? new { packSize = 10 })).Id;
        Ok(await Pharmacy.Owner.PutAsync($"/api/v1/branches/{Pharmacy.BranchId}/inventory/reorder-settings/{medicine}", new { minQuantity = min, maxQuantity = max }));
        if (stock > 0)
        {
            await Pharmacy.BatchAsync(medicine, stock);
        }

        return medicine;
    }

    /// <summary>A posted receipt of one pack.</summary>
    private async Task<Guid> DeliveredAsync(Guid supplier, Guid medicine, decimal cost = 50m, int packs = 1)
    {
        var receipt = Ok(await Keeper.PostAsync(Receipts, Receipt(supplier, Line(medicine, paid: packs, bonus: 0, cost: cost, discount: 0))), 201).Id;
        Ok(await Keeper.PostAsync($"{Receipts}/{receipt}/post", key: Guid.NewGuid().ToString()));
        return receipt;
    }

    private async Task<JsonElement?> SuggestedAsync(Guid medicine, TestUser? user = null)
        => Ok(await (user ?? Keeper).GetAsync(Suggestions))["items"].EnumerateArray().Where(i => i.GetProperty("medicine").GetProperty("id").GetGuid() == medicine).Select(i => (JsonElement?)i).SingleOrDefault();

    private static object Chosen(Guid medicine, Guid? supplier, int packs = 7, decimal? cost = 50m) => new { medicineId = medicine, supplierId = supplier, orderedPacks = packs, expectedUnitCostPerPack = cost };

    private Task<ApiResponse> OrderAsync(TestUser? user = null, string? key = null, params object?[] lines) => (user ?? Keeper).PostAsync($"{Suggestions}/create-orders", new { lines }, key: key ?? Guid.NewGuid().ToString());

    private Task<long> OrdersAsync(Guid medicine)
        => Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.purchase_order_lines WHERE medicine_id = @m", ("m", medicine));

    [Fact] // US-05-22-AC1, TS-05-093: the numbers of the criterion
    public async Task Stock_and_open_orders_below_the_minimum_suggest_packs_from_the_last_supplier()
    {
        var (s1, s2) = (await SupplierAsync(), await SupplierAsync());
        var medicine = await LeveledAsync();
        var order = (await ApprovedAsync(Ordered(medicine, 3, 50m))).Id;
        object[] one = [Line(medicine, "HALF", paid: 1, bonus: 0)];
        Task<ApiResponse> ForOrder() => Keeper.PostAsync(Receipts, new { supplierId = Supplier, supplierDeliveryDate = Date(Today), purchaseOrderId = order, lines = one });
        Ok(await Keeper.PostAsync($"{Receipts}/{Ok(await ForOrder(), 201).Id}/post", key: Guid.NewGuid().ToString())); // 2 of 3 packs are still to come
        Ok(await ForOrder(), 201); // a draft receives nothing
        await CancelledAsync((await ApprovedAsync(Ordered(medicine, 9, 50m))).Id);
        await DeliveredAsync(s2, medicine, 40m);
        await DeliveredAsync(s1, medicine, 50m); // 10 + 10 + 10 = 30 units
        await ReversedAsync(await DeliveredAsync(s2, medicine, 45m));
        await Pharmacy.BatchAsync(medicine, 500, expiry: Today); // expired stock does not count
        await ActivatorUtilities.CreateInstance<LowStockJob>(Pharmacy.Factory.Services).RunAsync(CancellationToken.None);

        var suggestion = (await SuggestedAsync(medicine))!.Value;
        (suggestion.GetProperty("sellable").GetInt32(), suggestion.GetProperty("onOrder").GetInt32(), suggestion.GetProperty("suggestedPacks").GetInt32()).Should().Be((30, 20, 7), "ceil((120 - 50) / 10)");
        suggestion.GetProperty("supplier").GetProperty("id").GetGuid().Should().Be(s1);
        suggestion.GetProperty("lowSince").ValueKind.Should().Be(JsonValueKind.String, "it is on the list of low stock");
        suggestion.GetProperty("lastUnitCostPerPack").GetDecimal().Should().BeGreaterThan(0);

        var created = Ok(await OrderAsync(lines: Chosen(medicine, s1)), 201)["items"].EnumerateArray().Single();
        var draft = await OrderAsync(created.GetProperty("id").GetGuid());
        (draft["status"].GetString(), draft["supplier"].GetProperty("id").GetGuid(), Lines(draft).Single().GetProperty("orderedPacks").GetInt32(), draft["totalAmount"].GetDecimal()).Should().Be(("Draft", s1, 7, 350.00m));
        suggestion = (await SuggestedAsync(medicine))!.Value;
        (suggestion.GetProperty("onOrder").GetInt32(), suggestion.GetProperty("waitingPacks").GetInt32()).Should().Be((20, 7), "a draft is not on order yet, but it is shown");
    }

    private async Task ReversedAsync(Guid receipt) => Ok(await Manager.PostAsync($"{Receipts}/{receipt}/reverse", new { reason = "Entered twice by mistake" }, key: Guid.NewGuid().ToString()));

    private async Task CancelledAsync(Guid order) => Ok(await DoAsync(order, "cancel", body: new { reason = Reason }));

    [Fact] // US-05-22-AC1, FR-05-052: one draft for each supplier, and the last cost when none is sent
    public async Task The_chosen_suggestions_become_one_draft_for_each_supplier()
    {
        var (s1, s2) = (await SupplierAsync(), await SupplierAsync());
        var (a, b, c) = (await LeveledAsync(), await LeveledAsync(), await LeveledAsync());
        await DeliveredAsync(s1, a, 50m);
        var key = Guid.NewGuid().ToString();
        object[] lines = [Chosen(a, s1, 12, null), Chosen(b, s2, 1, 10m), Chosen(c, s1, 2, 10m)];

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => OrderAsync(key: key, lines: lines)));

        answers.Should().OnlyContain(r => r.Status == 201);
        answers.Select(r => r.Text).Distinct().Should().ContainSingle("a repeated request creates nothing (TS-05-094)");
        var orders = answers[0]["items"].EnumerateArray().ToList();
        orders.Select(o => (o.GetProperty("supplier").GetProperty("id").GetGuid(), o.GetProperty("lineCount").GetInt32(), o.GetProperty("totalAmount").GetDecimal()))
            .Should().Equal((s1, 2, 620.00m), (s2, 1, 10.00m));
        orders.Select(o => o.GetProperty("number").GetString()).Should().OnlyHaveUniqueItems();
        (await OrdersAsync(a), await OrdersAsync(b), await OrdersAsync(c)).Should().Be((1, 1, 1));
    }

    [Fact] // US-05-22-AC1: somebody approved an order after the first request; the repeated one still gets its answer
    public async Task A_repeated_request_gets_its_first_answer_also_when_nothing_is_suggested_any_more()
    {
        var medicine = await LeveledAsync();
        var key = Guid.NewGuid().ToString();
        var first = Ok(await OrderAsync(key: key, lines: Chosen(medicine, Supplier, 12)), 201);
        var order = first["items"][0].GetProperty("id").GetGuid();
        Ok(await DoAsync(order, "submit", Keeper));
        Ok(await DoAsync(order, "approve"));
        (await SuggestedAsync(medicine)).Should().BeNull();

        Ok(await OrderAsync(key: key, lines: Chosen(medicine, Supplier, 12)), 201).Text.Should().Be(first.Text);
        var second = await OrderAsync(lines: Chosen(medicine, Supplier, 12));
        Refused(second, 409, "PROCUREMENT.MEDICINE_NOT_SUGGESTED");
        Codes(second, "lines[0].medicineId").Should().Equal("PROCUREMENT.MEDICINE_NOT_SUGGESTED");
        (await OrdersAsync(medicine)).Should().Be(1);
    }

    [Fact] // US-05-22-AC2, TS-05-094
    public async Task Medicines_above_the_minimum_without_levels_or_inactive_are_not_suggested()
    {
        var (exact, above, without) = (await LeveledAsync(60), await LeveledAsync(61), (await Pharmacy.MedicineAsync(new { packSize = 10, defaultMinStock = 50 })).Id);
        await Pharmacy.BatchAsync(without, 5);
        var inactive = await LeveledAsync();
        Ok(await Pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{inactive}/deactivate", new { reason = "Not sold any more" }));

        (await SuggestedAsync(exact))!.Value.GetProperty("suggestedPacks").GetInt32().Should().Be(6);
        (await SuggestedAsync(exact))!.Value.GetProperty("supplier").ValueKind.Should().Be(JsonValueKind.Null, "nobody has delivered it yet (E-18)");
        foreach (var medicine in new[] { above, without, inactive })
        {
            (await SuggestedAsync(medicine)).Should().BeNull();
        }

        Refused(await OrderAsync(lines: [Chosen(exact, Supplier), Chosen(above, Supplier)]), 409, "PROCUREMENT.MEDICINE_NOT_SUGGESTED");
        Refused(await OrderAsync(lines: [Chosen(exact, Supplier), Chosen(inactive, Supplier)]), 422, "PROCUREMENT.MEDICINE_INACTIVE");
        (await OrdersAsync(exact)).Should().Be(0, "all orders are created or none");
    }

    [Fact] // US-05-22-AC2, TS-05-094
    public async Task Wrong_lines_are_named_and_nothing_is_created()
    {
        var (medicine, other, closed) = (await LeveledAsync(), await LeveledAsync(), await SupplierAsync());
        await DeactivateSupplierAsync(closed);

        var wrong = await OrderAsync(lines: [Chosen(medicine, null, 0), Chosen(medicine, Supplier), null]);
        wrong.Status.Should().Be(400);
        (wrong.FieldError("lines[0].supplierId"), wrong.FieldError("lines[0].orderedPacks"), wrong.FieldError("lines[1].medicineId"), wrong.FieldError("lines[2].medicineId"))
            .Should().Be(("COMMON.REQUIRED", "PROCUREMENT.INVALID_QUANTITY", "PROCUREMENT.PURCHASE_ORDER_DUPLICATE_MEDICINE", "COMMON.REQUIRED"));
        (await OrderAsync()).FieldError("lines").Should().Be("COMMON.REQUIRED");
        (await OrderAsync(lines: Chosen(medicine, Supplier, cost: null))).FieldError("lines[0].expectedUnitCostPerPack").Should().Be("PROCUREMENT.INVALID_UNIT_COST", "it was never bought");
        var inactive = await OrderAsync(lines: [Chosen(medicine, Supplier), Chosen(other, closed)]);
        Refused(inactive, 422, "PROCUREMENT.SUPPLIER_INACTIVE");
        Codes(inactive, "lines[1].supplierId").Should().Equal("PROCUREMENT.SUPPLIER_INACTIVE");
        Refused(await OrderAsync(lines: Chosen(medicine, Guid.NewGuid())), 404, "COMMON.NOT_FOUND");
        (await Keeper.PostAsync($"{Suggestions}/create-orders", new { lines = new[] { Chosen(medicine, Supplier) } })).Status.Should().Be(400, "the key is required");
        (await OrdersAsync(medicine)).Should().Be(0);
    }

    [Fact] // US-05-22-AC3, TS-05-095; the matrix of all roles is AuthorizationTests, another pharmacy (AC4) OtherOrganizationTests
    public async Task Reading_ordering_and_costs_need_their_permissions()
    {
        var medicine = await LeveledAsync();
        await DeliveredAsync(Supplier, medicine);
        var accountant = await Pharmacy.UserAsync("ACCOUNTANT");
        (await SuggestedAsync(medicine, accountant)).Should().NotBeNull();
        Refused(await OrderAsync(accountant, lines: Chosen(medicine, Supplier)), 403, "IDENTITY.PERMISSION_DENIED");
        Refused(await (await Pharmacy.UserAsync("PHARMACIST")).GetAsync(Suggestions), 403, "IDENTITY.PERMISSION_DENIED");
        Refused(await Keeper.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/purchase-suggestions"), 403, "IDENTITY.BRANCH_ACCESS_DENIED");

        await using var host = Pharmacy.Factory.Without("catalog.costs.read");
        using var client = await host.ClientAsync(Pharmacy);
        var text = await client.GetStringAsync(new Uri(Suggestions, UriKind.Relative));
        text.Should().Contain(medicine.ToString()).And.NotContain("lastUnitCostPerPack");
    }
}
