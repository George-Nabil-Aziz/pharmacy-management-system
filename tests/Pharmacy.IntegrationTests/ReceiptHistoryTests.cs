using System.Text.Json;
using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-08: receipt list, detail and purchase history.</summary>
public sealed class ReceiptHistoryTests(TestPharmacy pharmacy) : ReceiptTest(pharmacy)
{
    private string History { get; } = $"/api/v1/branches/{pharmacy.BranchId}/purchase-history";

    private async Task<ApiResponse> PostedAsync(Guid supplier, params object[] lines)
        => Ok(await Keeper.PostAsync($"{Receipts}/{Ok(await Keeper.PostAsync(Receipts, Receipt(supplier, lines)), 201).Id}/post", key: Guid.NewGuid().ToString()));

    private async Task ReverseAsync(Guid receipt) => Ok(await Manager.PostAsync($"{Receipts}/{receipt}/reverse", new { reason = "Entered twice by mistake" }, key: Guid.NewGuid().ToString()));

    /// <summary>As if the receipt had been posted on another day.</summary>
    private Task MoveAsync(Guid receipt, DateOnly date) => Pharmacy.ExecuteAsync(
        "UPDATE procurement.goods_receipts SET business_date = @d, posted_at = @d::timestamp AT TIME ZONE 'Africa/Cairo' + interval '12 hours' WHERE id = @id", ("d", date), ("id", receipt));

    private async Task<Guid[]> IdsAsync(string url, string property = "id")
    {
        var page = Ok(await Manager.GetAsync(url));
        var ids = page["items"].EnumerateArray().Select(i => i.GetProperty(property).GetGuid()).ToArray();
        page["totalCount"].GetInt32().Should().Be(ids.Length);
        return ids;
    }

    [Fact] // US-05-08-AC1, TS-05-036
    public async Task The_list_filters_and_sorts_by_posting_date()
    {
        var (medicine, other) = (await MedicineAsync(), await MedicineAsync());
        var october = new DateOnly(Today.Year - 1, 10, 1);
        var first = (await PostedAsync(Supplier, Line(medicine))).Id;
        var last = await PostedAsync(Supplier, Line(medicine), Line(other));
        var november = (await PostedAsync(Supplier, Line(other))).Id;
        var reversed = (await PostedAsync(Supplier, Line(medicine, "R1"))).Id;
        await PostedAsync(await SupplierAsync(), Line(medicine));
        await ReverseAsync(reversed);
        await MoveAsync(first, october);
        await MoveAsync(last.Id, october.AddDays(30));
        await MoveAsync(november, october.AddDays(31));
        var draft = (await DraftAsync(Line(medicine))).Id;
        var mine = $"{Receipts}?supplierId={Supplier}";

        (await IdsAsync($"{mine}&status=Posted&from={Date(october)}&to={Date(october.AddDays(30))}&page=1&pageSize=25")).Should().Equal(last.Id, first);
        (await IdsAsync(mine)).Should().Equal(draft, reversed, november, last.Id, first);
        (await IdsAsync($"{mine}&medicineId={other}")).Should().Equal(november, last.Id);
        (await IdsAsync($"{Receipts}?number={last["number"].GetString()!.ToLowerInvariant()}")).Should().Equal(last.Id);
        (await IdsAsync($"{mine}&status=Draft")).Should().Equal(draft);

        var page = Ok(await Manager.GetAsync($"{mine}&status=Posted&page=2&pageSize=1"));
        page["totalCount"].GetInt32().Should().Be(3);
        var item = page["items"][0];
        (item.GetProperty("id").GetGuid(), item.GetProperty("lineCount").GetInt32(), item.GetProperty("totalNetAmount").GetDecimal(), item.GetProperty("supplier").GetProperty("id").GetGuid()).Should().Be((last.Id, 2, 1938.00m, Supplier));

        (await Manager.GetAsync($"{Receipts}?status=Open")).FieldError("status").Should().Be("COMMON.INVALID_ENUM");
        (await Manager.GetAsync($"{Receipts}?from=2026-02-01&to=2026-01-01")).FieldError("from").Should().Be("COMMON.OUT_OF_RANGE");
        (await Manager.GetAsync($"{Receipts}?pageSize=101")).Status.Should().Be(400);
    }

    [Fact] // US-05-08-AC3 and edge cases, TS-05-038
    public async Task Purchase_history_shows_the_lines_of_posted_receipts()
    {
        var medicine = await Pharmacy.MedicineAsync(new { packSize = 20 });
        var receipts = new List<Guid>();
        foreach (var batch in new[] { "H1", "H2", "H3", "H4" })
        {
            receipts.Add((await PostedAsync(Supplier, Line(medicine.Id, batch))).Id);
            await MoveAsync(receipts[^1], Today.AddDays(receipts.Count - 10));
        }

        await ReverseAsync(receipts[1]);
        await DraftAsync(Line(medicine.Id));

        (await IdsAsync($"{History}?medicineId={medicine.Id}", "receiptId")).Should().Equal(receipts[3], receipts[2], receipts[0]);
        (await IdsAsync($"{History}?supplierId={Supplier}&from={Date(Today.AddDays(-7))}&to={Date(Today)}", "receiptId")).Should().Equal(receipts[3], receipts[2]);
        var row = Ok(await Manager.GetAsync($"{History}?medicineId={medicine.Id}"))["items"][0];
        (row.GetProperty("batchNumber").GetString(), row.GetProperty("paidPacks").GetInt32(), row.GetProperty("bonusPacks").GetInt32(), row.GetProperty("unitCostPerPack").GetDecimal(), row.GetProperty("discountPercent").GetDecimal(),
            row.GetProperty("effectiveUnitCost").GetDecimal(), row.GetProperty("businessDate").GetString()).Should().Be(("H4", 10, 1, 102.00m, 5m, 4.4045m, Date(Today.AddDays(-6))));
        row.GetProperty("supplier").GetProperty("id").GetGuid().Should().Be(Supplier);
        row.GetProperty("receiptNumber").GetString().Should().StartWith("CAI01-RCV-");
        row.GetProperty("medicine").GetProperty("code").GetString().Should().Be(medicine["code"].GetString());

        (await Manager.GetAsync($"{History}?from=2025-01-01&to=2026-01-01")).Status.Should().Be(200, "366 days");
        (await Manager.GetAsync($"{History}?from=2025-01-01&to=2026-01-02")).FieldError("from").Should().Be("COMMON.OUT_OF_RANGE");
        (await Manager.GetAsync($"{History}?from=2026-01-02&to=2026-01-01")).FieldError("from").Should().Be("COMMON.OUT_OF_RANGE");
    }

    [Fact] // US-05-08-AC4, AC5, TS-05-039, TS-05-040; roles without the permission are covered by AuthorizationTests
    public async Task Only_users_of_all_branches_see_the_purchases_of_all_branches()
    {
        var medicine = await MedicineAsync();
        var here = (await PostedAsync(Supplier, Line(medicine))).Id;
        var elsewhere = $"/api/v1/branches/{Pharmacy.OtherBranchId}/goods-receipts";
        var there = Ok(await Pharmacy.Owner.PostAsync(elsewhere, Receipt(Line(medicine))), 201).Id;
        Ok(await Pharmacy.Owner.PostAsync($"{elsewhere}/{there}/post", key: Guid.NewGuid().ToString()))["number"].GetString().Should().StartWith("ALX02-RCV-");

        (await Manager.GetAsync($"/api/v1/purchase-history?supplierId={Supplier}")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var all = Ok(await Pharmacy.Owner.GetAsync($"/api/v1/purchase-history?supplierId={Supplier}"))["items"].EnumerateArray().ToList();
        all.Select(i => (i.GetProperty("receiptId").GetGuid(), i.GetProperty("branchId").GetGuid())).Should().Equal((there, Pharmacy.OtherBranchId), (here, Pharmacy.BranchId));
        all[0].GetProperty("branchName").GetString().Should().Be("فرع الإسكندرية");
        (await IdsAsync($"{History}?medicineId={medicine}", "receiptId")).Should().Equal(here);
        (await IdsAsync($"{Receipts}?medicineId={medicine}")).Should().Equal(here);
    }

    [Fact] // US-05-08-AC2: header, lines and ETag always belong together
    public async Task A_receipt_read_during_edits_is_never_a_mixture()
    {
        var medicines = new[] { await MedicineAsync(), await MedicineAsync() };
        var draft = await DraftAsync(Line(medicines[0]));
        using var stop = new CancellationTokenSource();
        var reader = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var read = await ReadAsync(draft.Id);
                Lines(read).Sum(l => l.GetProperty("netAmount").GetDecimal()).Should().Be(read["totalNetAmount"].GetDecimal());
            }
        });

        for (var i = 1; i <= 30; i++)
        {
            draft = Ok(await Keeper.PutAsync($"{Receipts}/{draft.Id}", Receipt(Line(medicines[i % 2], paid: i, bonus: 0)), draft.ETag));
        }

        await stop.CancelAsync();
        await reader;
    }
}
