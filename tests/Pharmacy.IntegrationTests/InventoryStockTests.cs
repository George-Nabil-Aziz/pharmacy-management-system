using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Inventory.Infrastructure.Stock;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-07 stock overview and US-04-08 stock card.</summary>
public sealed class InventoryStockTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private static readonly string[] Quantities = ["onHand", "reserved", "sellable", "nearExpiry", "expired", "quarantined"];

    private static List<JsonElement> Items(ApiResponse page)
    {
        page.Status.Should().Be(200, page.Text);
        return [.. page["items"].EnumerateArray()];
    }

    private static IEnumerable<Guid> Medicines(ApiResponse page) => Items(page).Select(i => i.GetProperty("medicine").GetProperty("id").GetGuid());

    /// <summary>One document for each movement, on one batch or several.</summary>
    private async Task PostAsync(params (Guid Batch, MovementType Type, int Quantity)[] movements)
    {
        var context = await Pharmacy.StockContextAsync();
        foreach (var (batch, type, quantity) in movements)
        {
            (await Db.TransactAsync(async s => await StockLedger.PostAsync(s, context, await StockLedger.LockAsync(s, context, [batch]), Guid.NewGuid(), [new(batch, type, quantity, null)]) is { } error
                ? Result.Failure(error) : Result.Success())).IsSuccess.Should().BeTrue();
        }
    }

    [Fact] // US-04-07-AC1, AC4, TS-04-048, TS-04-051
    public async Task The_overview_adds_up_the_batches_of_a_medicine()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var name = Unique("Amoxil");
        var medicine = (await Pharmacy.MedicineAsync(new { tradeNameEn = name })).Id;
        await Pharmacy.BatchAsync(medicine, 40, today.AddDays(200), 12.5m, reserved: 5);
        await Pharmacy.BatchAsync(medicine, 10, today.AddDays(60), 13);
        await Pharmacy.BatchAsync(medicine, 3, today, 11);
        await Pharmacy.BatchAsync(medicine, 7, today.AddDays(200), 0.0050m, quarantined: true);
        await Pharmacy.BatchAsync(medicine, 99, branch: Pharmacy.OtherBranchId);

        var row = Items(await Pharmacy.Owner.GetAsync($"{Url}/stock?search={name}")).Single();
        Quantities.Select(f => row.GetProperty(f).GetInt32()).Should().Equal(60, 5, 45, 10, 3, 7);
        row.GetProperty("earliestSellableExpiry").GetString().Should().Be($"{today.AddDays(60):yyyy-MM-dd}");
        row.GetProperty("onHandValue").GetDecimal().Should().Be(663.04m, "500 + 130 + 33 + 0.035");

        var cashier = await Pharmacy.UserAsync("CASHIER");
        (await cashier.GetAsync($"{Url}/stock?search={name}")).Text.Should().NotContain("onHandValue");
        (await cashier.GetAsync($"{Url}/stock?sort=-onHandValue")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }

    [Fact] // US-04-07-AC4, US-04-26: values are rounded for each batch, so that the overview and the value report agree
    public async Task The_value_in_the_overview_is_that_of_the_report()
    {
        var name = Unique("Rounding");
        var medicine = (await Pharmacy.MedicineAsync(new { tradeNameEn = name })).Id;
        await Pharmacy.BatchAsync(medicine, 1, cost: 1.0040m);
        await Pharmacy.BatchAsync(medicine, 1, cost: 2.0040m);

        var row = Items(await Pharmacy.Owner.GetAsync($"{Url}/stock?search={name}")).Single();

        var valuation = await Pharmacy.Owner.GetAsync($"{Url}/valuation");
        var reported = valuation["items"].EnumerateArray().Single(i => i.GetProperty("medicine").GetProperty("id").GetGuid() == medicine).GetProperty("value").GetDecimal();
        (row.GetProperty("onHandValue").GetDecimal(), reported).Should().Be((3.00m, 3.00m));
    }

    [Fact] // US-04-07-AC5, US-02-10-AC4, TS-04-052, TS-02-055 (another organization: D-03; one figure for all branches: D-17)
    public async Task Stock_is_visible_with_the_permission_and_in_the_own_branches_only()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        await Pharmacy.BatchAsync(medicine, 5);
        await Pharmacy.BatchAsync(medicine, 8, branch: Pharmacy.OtherBranchId);
        var other = $"/api/v1/branches/{Pharmacy.OtherBranchId}/inventory/stock";
        int OnHand(ApiResponse stock) => Items(stock).Single(i => i.GetProperty("medicine").GetProperty("id").GetGuid() == medicine).GetProperty("onHand").GetInt32();

        var keeper = await Pharmacy.UserAsync("INVENTORY");
        OnHand(await keeper.GetAsync($"{Url}/stock?pageSize=100")).Should().Be(5);
        var refused = await keeper.GetAsync(other);
        (refused.Status, refused.Code).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));

        var accountant = await Pharmacy.UserAsync("ACCOUNTANT", allBranches: true);
        (OnHand(await accountant.GetAsync($"{Url}/stock?pageSize=100")), OnHand(await accountant.GetAsync($"{other}?pageSize=100"))).Should().Be((5, 8));

        // Every role may read stock, so the user without the permission has no role.
        await Pharmacy.ExecuteAsync("DELETE FROM identity.user_roles WHERE user_id = @u", ("u", keeper.Id));
        refused = await keeper.GetAsync($"{Url}/stock");
        (refused.Status, refused.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
    }

    [Fact] // US-04-07-AC3, TS-04-050
    public async Task The_overview_is_searched_filtered_sorted_and_paged()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var category = await Pharmacy.CategoryAsync();
        var child = await Pharmacy.CategoryAsync(parentId: category);
        var word = $"Q{Guid.NewGuid():N}"[..10];
        var a = (await Pharmacy.MedicineAsync(new { tradeNameEn = $"Alpha {word}", tradeNameAr = "كونجستال", categoryId = category })).Id;
        var b = (await Pharmacy.MedicineAsync(new { tradeNameEn = $"Beta {word}", categoryId = child, barcodes = new[] { new { code = "TEST-42", format = "Internal" } } })).Id;
        var c = (await Pharmacy.MedicineAsync(new { tradeNameEn = $"Gamma {word}" })).Id;
        await Pharmacy.MedicineAsync(new { tradeNameEn = $"Never in stock {word}" });
        await Pharmacy.BatchAsync(a, 5, today.AddDays(300), 1);
        await Pharmacy.BatchAsync(b, 50, today.AddDays(20), 3);
        await Pharmacy.BatchAsync(c, 9, today, 2);

        async Task<IEnumerable<Guid>> Find(string query) => Medicines(await Pharmacy.Owner.GetAsync($"{Url}/stock?{query}"));
        (await Find($"search={word}")).Should().Equal(a, b, c);
        (await Find($"search={word}&sort=-name")).Should().Equal(c, b, a);
        (await Find($"search={word}&sort=-sellable")).Should().Equal(b, a, c);
        (await Find($"search={word}&sort=earliestSellableExpiry")).Should().Equal(b, a, c);
        (await Find($"search={word}&sort=onHandValue")).Should().Equal(a, c, b);
        (await Find($"search={word}&nearExpiry=true")).Should().Equal(b);
        (await Find($"search={word}&expired=true")).Should().Equal(c);
        (await Find($"categoryId={category}")).Should().Equal([a, b], "a category includes its subcategories");
        (await Find("search=كونجستال")).Should().Equal(a);
        (await Find("search=TEST-42")).Should().Equal(b);
        var page = await Pharmacy.Owner.GetAsync($"{Url}/stock?search={word}&page=2&pageSize=2");
        (Medicines(page).Single(), page["totalCount"].GetInt32()).Should().Be((c, 3));
        foreach (var query in new[] { "pageSize=101", "sort=price" })
        {
            (await Pharmacy.Owner.GetAsync($"{Url}/stock?{query}")).Code.Should().Be("COMMON.VALIDATION_FAILED");
        }
    }

    [Fact] // US-04-08-AC1, AC4, TS-04-054, TS-04-057
    public async Task The_card_shows_the_movements_of_a_batch_in_order_with_the_running_balance()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var batch = await Pharmacy.BatchAsync(medicine, 100);
        await Pharmacy.BatchAsync(medicine, 7);
        await PostAsync((batch, MovementType.Sale, 3), (batch, MovementType.SalesReturn, 1), (batch, MovementType.AdjustmentDecrease, 2));

        var rows = Items(await Pharmacy.Owner.GetAsync($"{Url}/medicines/{medicine}/stock-card?batchId={batch}"));

        rows.Select(r => (r.GetProperty("type").GetString(), r.GetProperty("quantityDelta").GetInt32(), r.GetProperty("balanceAfter").GetInt32()))
            .Should().Equal(("OpeningBalance", 100, 100), ("Sale", -3, 97), ("SalesReturn", 1, 98), ("AdjustmentDecrease", -2, 96));
        rows[1].GetProperty("userId").GetGuid().Should().Be(Pharmacy.OwnerId);
        rows[1].GetProperty("unitCost").GetDecimal().Should().Be(12.5m);
        // Every system role that may read movements may also read costs, so the actor is made here.
        var withoutCosts = Pharmacy.OwnerActor() with { Permissions = new HashSet<string> { "inventory.movements.read", "reports.export" } };
        var card = Pharmacy.Factory.Services.GetRequiredService<StockCard>();
        var filter = new MovementFilter(batch, null, null, null, null, null, null);
        (await card.ListAsync(withoutCosts, Pharmacy.BranchId, medicine, filter, default)).Value!.Items.Should().HaveCount(4).And.OnlyContain(m => m.UnitCost == null);
        Encoding.UTF8.GetString((await card.ExportAsync(withoutCosts, Pharmacy.BranchId, medicine, filter, arabic: false, default)).Value!).Should().Contain("Document id").And.NotContain("Unit cost").And.NotContain("12.5");
        Items(await Pharmacy.Owner.GetAsync($"{Url}/movements?newestFirst=true&limit=1"))[0].GetProperty("type").GetString().Should().Be("AdjustmentDecrease");
    }

    [Fact] // US-04-08-AC1, AC3, TS-04-054: a document gets its number after its stock is posted
    public async Task The_card_shows_the_numbers_of_sales_and_receipts()
    {
        var medicine = (await Pharmacy.MedicineAsync(new { packSize = 10, price = new { packPrice = 10 }, prescriptionClass = "OTC" })).Id;
        var supplier = (await Pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = Unique("Supplier") })).Id;
        var expiry = $"{(await Pharmacy.StockContextAsync()).BusinessDate.AddYears(2):yyyy-MM-dd}";
        var receipts = $"/api/v1/branches/{Pharmacy.BranchId}/goods-receipts";
        async Task<ApiResponse> Receive(string batch)
        {
            var draft = await Pharmacy.Owner.PostAsync(receipts, new { supplierId = supplier, supplierDeliveryDate = $"{DateTime.UtcNow.AddDays(-1):yyyy-MM-dd}", lines = new[] { new { medicineId = medicine, batchNumber = batch, expiryDate = expiry, paidPacks = 5, bonusPacks = 0, unitCostPerPack = 6m, discountPercent = 0m } } });
            draft.Status.Should().Be(201, draft.Text);
            var posted = await Pharmacy.Owner.PostAsync($"{receipts}/{draft.Id}/post", key: Guid.NewGuid().ToString());
            posted.Status.Should().Be(200, posted.Text);
            return posted;
        }

        var kept = await Receive("B1");
        var sale = await (await Pharmacy.DrawerAsync()).SoldAsync(10, SaleData.Line(medicine));
        var reversed = await Receive("B2");
        (await Pharmacy.Owner.PostAsync($"{receipts}/{reversed.Id}/reverse", new { reason = "Delivered to the wrong branch" }, key: Guid.NewGuid().ToString())).Status.Should().Be(200);
        string?[] expected = [kept["number"].GetString(), sale["invoiceNumber"].GetString(), reversed["number"].GetString(), reversed["number"].GetString()];

        var rows = Items(await Pharmacy.Owner.GetAsync($"{Url}/medicines/{medicine}/stock-card"));
        rows.Select(r => r.GetProperty("type").GetString()).Should().Equal("Receipt", "Sale", "Receipt", "ReceiptReversal");
        rows.Select(r => r.GetProperty("sourceDocumentNumber").GetString()).Should().Equal(expected);
        rows[1].GetProperty("sourceDocumentId").GetGuid().Should().Be(sale.Id);
        var batch = await Pharmacy.Owner.GetAsync($"{Url}/batches/{rows[0].GetProperty("batchId").GetGuid()}");
        batch["movements"].EnumerateArray().Select(m => m.GetProperty("sourceDocumentNumber").GetString()).Should().Equal(expected[1], expected[0]);
        var file = (await Pharmacy.Owner.PostAsync($"{Url}/medicines/{medicine}/stock-card/export")).Text;
        expected.Should().OnlyContain(number => file.Contains($",{number},", StringComparison.Ordinal));
    }

    [Theory] // US-04-08-AC2, TS-04-055
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pages_have_no_gaps_and_no_duplicates(bool newestFirst)
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var (first, second) = (await Pharmacy.BatchAsync(medicine, 100), await Pharmacy.BatchAsync(medicine, 100));
        var context = await Pharmacy.StockContextAsync();
        await Db.TransactAsync(async s =>
        {
            await StockLedger.PostAsync(s, context, await StockLedger.LockAsync(s, context, [first, second]), Guid.NewGuid(),
                [.. Enumerable.Range(0, 20).Select(i => new Posting(i % 2 == 0 ? first : second, MovementType.Sale, 1, null))]);
            return Result.Success();
        });

        var (seen, cursor) = (new List<JsonElement>(), "");
        do
        {
            var page = await Pharmacy.Owner.GetAsync($"{Url}/medicines/{medicine}/stock-card?limit=7&newestFirst={newestFirst}&cursor={cursor}");
            seen.AddRange(Items(page));
            cursor = page["nextCursor"].GetString();
        }
        while (cursor is not null);

        seen.Should().HaveCount(22);
        foreach (var batch in seen.GroupBy(m => m.GetProperty("batchId").GetGuid()))
        {
            var sequences = batch.Select(m => m.GetProperty("batchSequence").GetInt64());
            (newestFirst ? sequences.Reverse() : sequences).Should().Equal(Enumerable.Range(1, 11).Select(n => (long)n));
        }

        Items(await Pharmacy.Owner.GetAsync($"{Url}/medicines/{medicine}/stock-card?type=OpeningBalance&from={context.BusinessDate:yyyy-MM-dd}&to={context.BusinessDate:yyyy-MM-dd}")).Should().HaveCount(2);
        Items(await Pharmacy.Owner.GetAsync($"{Url}/medicines/{medicine}/stock-card?from={context.BusinessDate.AddDays(1):yyyy-MM-dd}")).Should().BeEmpty();
        foreach (var query in new[] { "limit=201", "from=2027-02-01&to=2027-01-01", "type=Gift", "cursor=x" })
        {
            (await Pharmacy.Owner.GetAsync($"{Url}/medicines/{medicine}/stock-card?{query}")).Code.Should().Be("COMMON.VALIDATION_FAILED");
        }

        (await Pharmacy.Owner.GetAsync($"{Url}/medicines/{Guid.NewGuid()}/stock-card")).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // US-04-08-AC3, AC5, TS-04-056, TS-04-058
    public async Task The_card_is_exported_as_csv_in_the_language_of_the_user()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var batch = await Pharmacy.BatchAsync(medicine, 100, number: "-1A");
        await PostAsync((batch, MovementType.Sale, 3));
        var url = $"{Url}/medicines/{medicine}/stock-card/export";

        var file = await Pharmacy.Owner.PostAsync($"{url}?type=Sale");
        file.Status.Should().Be(200, file.Text);
        var lines = file.Text.TrimStart('\uFEFF').Split("\r\n");
        lines[0].Should().Be("Batch,Sequence,Business date,Time (UTC),Type,Quantity,Balance after,Document type,Document number,Document id,Unit cost");
        lines[1].Should().StartWith("'-1A,2,").And.Contain(",Sale,-3,97,Sale,").And.EndWith(",12.5000");
        lines.Should().HaveCount(3);
        (await Pharmacy.Owner.PostAsync($"{url}?lang=ar")).Text.Should().Contain("رقم التشغيلة");
        (await (await Pharmacy.UserAsync("INVENTORY")).PostAsync(url)).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "it needs reports.export too");
    }
}
