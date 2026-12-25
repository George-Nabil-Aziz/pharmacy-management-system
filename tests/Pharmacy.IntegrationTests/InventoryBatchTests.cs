using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Inventory.Infrastructure.Batches;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-01: batch list and detail.</summary>
public sealed class InventoryBatchTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private static List<JsonElement> Items(ApiResponse page) => [.. page["items"].EnumerateArray()];

    private static IEnumerable<Guid> Ids(ApiResponse page) => Items(page).Select(i => i.GetProperty("id").GetGuid());

    [Fact] // US-04-01-AC1, TS-04-001, FR-04-004
    public async Task The_list_is_filtered_and_sorted_by_expiry()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = (await Pharmacy.MedicineAsync(new { tradeNameEn = "Panadol", tradeNameAr = "بنادول" })).Id;
        var later = await Pharmacy.BatchAsync(medicine, 50, today.AddDays(80), number: "LOT-A1", reserved: 10);
        var sooner = await Pharmacy.BatchAsync(medicine, 5, today.AddDays(50), number: "LOT-B1");
        var empty = await Pharmacy.BatchAsync(medicine, 0, today.AddDays(200), number: "LOT-A2");
        await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 5);
        await Pharmacy.BatchAsync(medicine, 9, branch: Pharmacy.OtherBranchId);

        var page = await Pharmacy.Owner.GetAsync($"{Url}/batches?medicineId={medicine}&onlyWithStock=true");
        page.Status.Should().Be(200, page.Text);
        Ids(page).Should().Equal(sooner, later);
        page["totalCount"].GetInt64().Should().Be(2);
        var item = Items(page)[1];
        (item.GetProperty("batchNumber").GetString(), item.GetProperty("status").GetString(), item.GetProperty("onHand").GetInt32(), item.GetProperty("reserved").GetInt32(), item.GetProperty("sellable").GetInt32())
            .Should().Be(("LOT-A1", "Active", 50, 10, 40));
        item.GetProperty("medicine").GetProperty("tradeNameAr").GetString().Should().Be("بنادول");

        async Task<IEnumerable<Guid>> Filter(string query) => Ids(await Pharmacy.Owner.GetAsync($"{Url}/batches?medicineId={medicine}&{query}"));
        (await Filter("batchNumber=lot-a")).Should().Equal(later, empty);
        (await Filter("batchNumber=LOT-A%C2%A0")).Should().Equal([later, empty], "spaces around it do not matter");
        (await Filter("batchNumber=%25")).Should().BeEmpty("the text is not a pattern");
        (await Filter("status=Depleted")).Should().Equal(empty);
        (await Filter($"expiryFrom={today.AddDays(51):yyyy-MM-dd}&expiryTo={today.AddDays(80):yyyy-MM-dd}")).Should().Equal(later);
        (await Filter("pageSize=1&page=2")).Should().Equal(later);
        (await Filter($"supplierId={Guid.NewGuid()}")).Should().BeEmpty();
    }

    [Theory] // US-04-01 validation rules
    [InlineData("pageSize=101")]
    [InlineData("status=Sold")]
    [InlineData("expiryFrom=2027-02-01&expiryTo=2027-01-01")]
    public async Task Invalid_filters_are_refused(string query)
        => (await Pharmacy.Owner.GetAsync($"{Url}/batches?{query}")).Code.Should().Be("COMMON.VALIDATION_FAILED");

    [Fact] // US-04-01-AC2, TS-04-002 (without transfers, D-17)
    public async Task The_detail_shows_the_balance_and_the_newest_movements_first()
    {
        var batch = await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 0);

        var detail = await Pharmacy.Owner.GetAsync($"{Url}/batches/{batch}");

        detail.Status.Should().Be(200, detail.Text);
        detail.ETag.Should().NotBeNull();
        detail["saleEligible"].GetBoolean().Should().BeFalse("nothing is left");
        detail["movements"].EnumerateArray().Select(m => (m.GetProperty("batchSequence").GetInt64(), m.GetProperty("type").GetString(), m.GetProperty("balanceAfter").GetInt32()))
            .Should().Equal((2, "AdjustmentDecrease", 0), (1, "OpeningBalance", 1));
        detail["onHandValue"].GetDecimal().Should().Be(0);
    }

    [Fact] // US-04-01-AC4, TS-04-004 (CS-02): computed live, whatever the stored status says
    public async Task A_batch_that_may_not_be_sold_shows_nothing_sellable_and_why()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        await Pharmacy.ExecuteAsync("INSERT INTO org.branch_settings (organization_id, branch_id, key, value, updated_by) VALUES (@o, @b, 'DoNotSellWindowDays', '30', @u) ON CONFLICT DO NOTHING",
            ("o", Pharmacy.OrganizationId), ("b", Pharmacy.BranchId), ("u", Pharmacy.OwnerId));
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var expired = await Pharmacy.BatchAsync(medicine, 15, today);
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET status = 'Active' WHERE id = @id", ("id", expired));
        await Pharmacy.BatchAsync(medicine, 15, today.AddDays(30));
        await Pharmacy.BatchAsync(medicine, 15, today.AddDays(31));
        await Pharmacy.BatchAsync(medicine, 15, today.AddDays(90), quarantined: true);

        var items = Items(await Pharmacy.Owner.GetAsync($"{Url}/batches?medicineId={medicine}"));

        items.Select(i => (i.GetProperty("sellable").GetInt32(), i.GetProperty("saleEligible").GetBoolean(), i.GetProperty("ineligibleReason").GetString()))
            .Should().Equal((0, false, "Expired"), (0, false, "DoNotSellWindow"), (15, true, null), (0, false, "Quarantined"));
    }

    [Fact] // US-04-01-AC5, TS-04-005
    public async Task Costs_are_only_for_holders_of_the_inventory_reports_permission()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var batch = await Pharmacy.BatchAsync(medicine, 3, cost: 0.1050m);
        // Every system role that may read batches may also read costs, so the actor is made here. Null is left out of the answer.
        var withoutCosts = Pharmacy.OwnerActor() with { Permissions = new HashSet<string> { "inventory.batches.read" } };
        var batches = Pharmacy.Factory.Services.GetRequiredService<BatchQueries>();

        var listed = (await batches.ListAsync(withoutCosts, Pharmacy.BranchId, new BatchFilter(medicine, null, null, null, null, null, null, null, null), default)).Value!.Items.Single();
        foreach (var view in new[] { listed, (await batches.GetAsync(withoutCosts, Pharmacy.BranchId, batch, default)).Value! })
        {
            JsonSerializer.Serialize(view, JsonSerializerOptions.Web).Should().Contain("batchNumber").And.NotContain("unitCost").And.NotContain("onHandValue");
        }

        var seen = Items(await Pharmacy.Owner.GetAsync($"{Url}/batches?medicineId={medicine}"))[0];
        (seen.GetProperty("unitCost").GetDecimal(), seen.GetProperty("onHandValue").GetDecimal()).Should().Be((0.105m, 0.32m), "0.315 rounds away from zero");
    }

    [Fact] // US-04-15-AC7, TS-04-108
    public async Task The_near_expiry_list_shows_what_expires_first()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var near = await Pharmacy.BatchAsync(medicine, 1, today.AddDays(90));
        var expired = await Pharmacy.BatchAsync(medicine, 1, today.AddDays(-1));
        await Pharmacy.BatchAsync(medicine, 1, today.AddDays(91));
        await Pharmacy.BatchAsync(medicine, 0, today.AddDays(5));

        var cashier = await Pharmacy.UserAsync("CASHIER");
        var list = await cashier.GetAsync($"{Url}/near-expiry?medicineId={medicine}");
        list["items"].EnumerateArray().Select(b => b.GetProperty("id").GetGuid()).Should().Equal(expired, near);
        list.Text.Should().NotContain("unitCost");
    }

    [Fact] // US-04-01-AC7, TS-04-006; the permission and branch checks of every route are in AuthorizationTests
    public async Task A_batch_of_another_branch_is_not_found_through_this_one()
    {
        var batch = await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 3, branch: Pharmacy.OtherBranchId);

        (await Pharmacy.Owner.GetAsync($"{Url}/batches/{batch}")).Code.Should().Be("COMMON.NOT_FOUND");
        (await Pharmacy.Owner.GetAsync($"{Url}/batches/{Guid.NewGuid()}")).Status.Should().Be(404);
        (await Pharmacy.Owner.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/inventory/batches/{batch}")).Status.Should().Be(200);
    }
}
