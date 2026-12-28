using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-06 and US-05-07: posting to stock and reversing; US-05-05: the shelf life when posting.</summary>
public sealed class ReceiptPostingTests(TestPharmacy pharmacy) : ReceiptTest(pharmacy)
{
    private const string Reason = "Duplicate entry of delivery note DN-5531";

    private Task<ApiResponse> PostAsync(Guid receipt, TestUser? user = null, string? key = null, string? ifMatch = null, object? body = null)
        => (user ?? Keeper).PostAsync($"{Receipts}/{receipt}/post", body, ifMatch, key ?? Guid.NewGuid().ToString());

    private Task<ApiResponse> ReverseAsync(Guid receipt, TestUser? user = null, string? key = null, string? reason = Reason)
        => (user ?? Manager).PostAsync($"{Receipts}/{receipt}/reverse", new { reason }, key: key ?? Guid.NewGuid().ToString());

    private async Task<ApiResponse> PostedAsync(params object[] lines) => Ok(await PostAsync((await DraftAsync(lines)).Id));

    private static Guid Batch(ApiResponse receipt, int line = 0) => Lines(receipt)[line].GetProperty("batchId").GetGuid();

    private static int Number(ApiResponse receipt) => int.Parse(receipt["number"].GetString()!.Split('-')[^1], CultureInfo.InvariantCulture);

    private Task<long> CountAsync(string table, Guid medicine) => Pharmacy.ScalarAsync<long>($"SELECT count(*) FROM {table} WHERE medicine_id = @m", ("m", medicine));

    /// <summary>Takes stock out as a sale does; false when there was not enough.</summary>
    private async Task<bool> SellAsync(Guid batch, int quantity)
    {
        var context = await Pharmacy.StockContextAsync();
        return (await Db.TransactAsync(async s =>
        {
            var failure = await Pharmacy.Factory.Services.GetRequiredService<IInventoryLedger>().IssueAsync(s.Transaction!, context, StockIssue.Sale, Guid.NewGuid(), [new(batch, quantity, Guid.NewGuid())], s.Ct);
            return failure is null ? Result.Success() : Result.Failure(new Error(failure.Code, failure.Message, ErrorKind.Conflict));
        })).IsSuccess;
    }

    [Fact] // US-05-06-AC1, TS-05-026
    public async Task Posting_brings_the_lines_into_stock_with_number_cost_and_audit()
    {
        var (m1, m2) = (await MedicineAsync(20), await MedicineAsync(10));

        var posted = await PostedAsync(Line(m1), Line(m2, "C7", paid: 5, bonus: 0, cost: 50, discount: 0));

        posted["status"].GetString().Should().Be("Posted");
        posted["number"].GetString().Should().MatchRegex($"^CAI01-RCV-{Today.Year}-[0-9]{{6}}$");
        posted["businessDate"].GetString().Should().Be(Date(Today));
        posted["totalNetAmount"].GetDecimal().Should().Be(1219.00m);
        (await Pharmacy.BalanceAsync(Batch(posted))).Should().Be((220, 0, 1L, "Active"));
        (await Pharmacy.BalanceAsync(Batch(posted, 1))).Should().Be((50, 0, 1L, "Active"));
        await using var s = await new Db(Pharmacy.ConnectionString).OpenAsync();
        (await s.QueryAsync("""
            SELECT m.type, m.source_document_type, m.source_line_id, m.quantity_delta, b.unit_cost, b.supplier_id
            FROM inventory.stock_movements m JOIN inventory.batches b ON b.id = m.batch_id WHERE m.source_document_id = @d
            """, r => (r.GetString(0), r.GetString(1), r.GetGuid(2), r.GetInt32(3), r.GetDecimal(4), r.GetGuid(5)), ("d", posted.Id))).Should().BeEquivalentTo(
        [
            ("Receipt", "GoodsReceipt", Lines(posted)[0].GetProperty("id").GetGuid(), 220, 4.4045m, Supplier),
            ("Receipt", "GoodsReceipt", Lines(posted)[1].GetProperty("id").GetGuid(), 50, 5.0000m, Supplier),
        ]);
        (await Pharmacy.ScalarAsync<decimal>("SELECT last_purchase_cost FROM catalog.medicines WHERE id = @m", ("m", m1))).Should().Be(4.4045m);
        (await Pharmacy.ScalarAsync<decimal>("SELECT last_purchase_cost FROM catalog.medicines WHERE id = @m", ("m", m2))).Should().Be(5.0000m);
        (await Pharmacy.AuditCountAsync("PROCUREMENT.RECEIPT_POSTED", posted.Id)).Should().Be(1);
        (await ReadAsync(posted.Id)).Text.Should().Be(posted.Text);

        foreach (var response in new[] { await PostAsync(posted.Id), await Keeper.PutAsync($"{Receipts}/{posted.Id}", Receipt(), posted.ETag), await Keeper.DeleteAsync($"{Receipts}/{posted.Id}") })
        {
            (response.Status, response.Code).Should().Be((409, "PROCUREMENT.RECEIPT_NOT_DRAFT"));
        }
    }

    [Fact] // US-05-06-AC2 and edge cases, TS-05-027, E-01, E-02, E-03, FR-05-019
    public async Task Only_the_same_number_expiry_cost_and_supplier_share_a_batch()
    {
        var medicine = await MedicineAsync();
        var first = Batch(await PostedAsync(Line(medicine, "B1")));

        var second = await PostedAsync(Line(medicine, " b1 "), Line(medicine, "B1", cost: 97), Line(medicine, "B2"), Line(medicine, "B1", paid: 0, bonus: 5, cost: 0), Line(medicine, "B1", paid: 0, bonus: 2, cost: 0));
        var other = Ok(await PostAsync(Ok(await Keeper.PostAsync(Receipts, Receipt(await SupplierAsync(), Line(medicine, "B1"))), 201).Id));

        Batch(second).Should().Be(first);
        Batch(second, 4).Should().Be(Batch(second, 3), "two lines of one batch are two movements");
        (await Pharmacy.BalanceAsync(first)).Should().Be((440, 0, 2L, "Active"));
        (await Pharmacy.BalanceAsync(Batch(second, 3))).Should().Be((140, 0, 2L, "Active"));
        new[] { first, Batch(second, 1), Batch(second, 2), Batch(second, 3), Batch(other) }.Should().OnlyHaveUniqueItems();
        (await CountAsync("inventory.batches", medicine)).Should().Be(5);
        (await SellAsync(first, 440)).Should().BeTrue();
        Batch(await PostedAsync(Line(medicine, "B1"))).Should().Be(first, "a depleted batch is used again");
    }

    [Fact] // US-05-06-AC8, TS-05-105, FR-05-019, E-01
    public async Task Free_goods_do_not_change_the_last_purchase_cost()
    {
        var (medicine, other) = (await MedicineAsync(), await MedicineAsync());
        async Task<decimal?> LastCost(Guid id) => (await Pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/{id}")).Body.TryGetProperty("lastPurchaseCost", out var cost) && cost.ValueKind == JsonValueKind.Number ? cost.GetDecimal() : null;
        object Bonus(Guid id) => Line(id, "FREE", paid: 0, bonus: 5, cost: 0, discount: 0);

        await PostedAsync(Bonus(medicine), Line(medicine, "GIFT", discount: 100));
        (await LastCost(medicine)).Should().BeNull("nothing was paid yet");

        await PostedAsync(Line(medicine), Line(medicine, "B2", bonus: 0, cost: 60, discount: 0), Bonus(medicine), Bonus(other));
        (await LastCost(medicine)).Should().Be(3m, "the last line with a cost counts");
        (await LastCost(other)).Should().BeNull();

        var free = await PostedAsync(Line(medicine, "GIFT", discount: 100));
        (await LastCost(medicine)).Should().Be(3m);
        Ok(await ReverseAsync(free.Id));
        (await LastCost(medicine)).Should().Be(3m, "a reversal does not touch it");
        await PostedAsync(Line(medicine, "B3", paid: 1, bonus: 0, cost: 80, discount: 0));
        (await LastCost(medicine)).Should().Be(4m);
    }

    [Fact] // VR-04-006 (US-05-05-AC5 needs a confirmation that Inventory does not offer yet)
    public async Task Another_expiry_date_of_a_known_batch_number_is_refused()
    {
        var medicine = await MedicineAsync();
        await PostedAsync(Line(medicine, "XY9"));

        var refused = await PostAsync((await DraftAsync(Line(medicine, "xy9", Date(Today.AddYears(1))))).Id);

        (refused.Status, refused.Code, refused["existingExpiryDate"].GetString()).Should().Be((422, "INVENTORY.BATCH_EXPIRY_MISMATCH", Date(Today.AddYears(2))));
    }

    [Fact] // US-05-06-AC4, TS-05-028 (CS-11)
    public async Task The_same_request_posts_once()
    {
        var medicine = await MedicineAsync();
        var (draft, key) = (await DraftAsync(Line(medicine)), Guid.NewGuid().ToString());

        (await Keeper.PostAsync($"{Receipts}/{draft.Id}/post")).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        var answers = (await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => PostAsync(draft.Id, key: key)))).ToList();
        for (var i = 0; i < 3; i++)
        {
            answers.Add(await PostAsync(draft.Id, key: key));
        }

        answers.Should().OnlyContain(a => a.Status == 200);
        answers.Select(a => a.Text).Distinct().Should().ContainSingle();
        answers.Select(a => a.ETag).Distinct().Should().ContainSingle();
        (await PostAsync(draft.Id, key: key, body: new { other = true })).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REUSED");
        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(1);
        (await Pharmacy.AuditCountAsync("PROCUREMENT.RECEIPT_POSTED", draft.Id)).Should().Be(1);
        Number(await PostedAsync(Line(medicine))).Should().Be(Number(answers[0]) + 1, "the repeated requests used no number");
    }

    [Fact] // US-05-06-AC5, TS-05-029
    public async Task Two_users_who_post_the_same_draft_post_it_once()
    {
        for (var i = 0; i < 5; i++)
        {
            var draft = await DraftAsync(Line(await MedicineAsync()));

            var answers = await Task.WhenAll(PostAsync(draft.Id), PostAsync(draft.Id, Manager), PostAsync(draft.Id, Pharmacy.Owner));

            answers.Select(a => a.Status).Should().BeEquivalentTo([200, 409, 409]);
            answers.Where(a => a.Status == 409).Should().OnlyContain(a => a.Code == "PROCUREMENT.RECEIPT_NOT_DRAFT");
            (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(1);
        }
    }

    [Fact] // US-05-04-AC3, FR-05-021: stock always gets what the posted document says
    public async Task Posting_and_editing_at_the_same_moment_never_mix()
    {
        for (var i = 0; i < 8; i++)
        {
            var medicine = await MedicineAsync();
            var draft = await DraftAsync(Line(medicine, "B1"), Line(medicine, "B2"));
            var edit = Keeper.PutAsync($"{Receipts}/{draft.Id}", Receipt(Line(medicine, "B3", paid: 1, bonus: 0)), draft.ETag);
            var post = PostAsync(draft.Id, Manager, ifMatch: i % 2 == 0 ? draft.ETag : null);

            var (edited, posted) = (await edit, await post);

            var expected = (edited.Status, posted.Status) switch
            {
                (200, 200) => 20, // edited first, posted as edited
                (409, 200) => 440,
                (200, 412) => 0, // edited first, and the posting wanted the version it knew
                var other => throw new InvalidOperationException($"{other}: {edited.Text} {posted.Text}"),
            };
            (await Pharmacy.ScalarAsync<long>("SELECT COALESCE(sum(on_hand), 0) FROM inventory.batch_balances WHERE medicine_id = @m", ("m", medicine))).Should().Be(expected);
            Lines(await ReadAsync(draft.Id)).Sum(l => l.GetProperty("receivedBaseUnits").GetInt32()).Should().Be(expected == 0 ? 20 : expected);
        }
    }

    [Fact] // US-05-06-AC6, TS-05-029 (CS-10)
    public async Task A_failure_at_any_write_leaves_a_draft_and_no_trace()
    {
        var medicine = await MedicineAsync();
        var before = Number(await PostedAsync(Line(medicine)));
        var draft = await DraftAsync(Line(medicine, "F1"), Line(medicine, "F2", Date(Today.AddDays(30)), reason: "Supplier takes it back"), Line(await MedicineAsync(), "F3"));
        var key = Guid.NewGuid().ToString();

        await Pharmacy.AssertNoTraceAsync(
            ["platform.idempotency_records", "inventory.batches", "inventory.batch_balances", "inventory.stock_movements", "catalog.medicines", "procurement.goods_receipt_lines", "org.document_sequences", "platform.audit_logs", "procurement.goods_receipts"],
            async () =>
            {
                var failed = await PostAsync(draft.Id, Manager, key);
                (await ReadAsync(draft.Id)).Text.Should().Be(draft.Text);
                if (failed.Status == 500) throw new InvalidOperationException("rolled back");
            });

        Number(Ok(await PostAsync(draft.Id, Manager, key))).Should().Be(before + 1, "the failed attempts used no number");
    }

    [Fact] // US-05-05-AC1, AC2, AC4, AC5, TS-05-021, TS-05-024, TS-05-025, E-04, E-05
    public async Task The_posting_checks_the_draft_again()
    {
        var (medicine, withdrawn, supplier) = (await MedicineAsync(), await MedicineAsync(), await SupplierAsync());
        async Task RefusedAsync(TestUser user, Guid draft, int status, string code)
        {
            var refused = await PostAsync(draft, user);
            (refused.Status, refused.Code).Should().Be((status, code), refused.Text);
            (await ReadAsync(draft))["status"].GetString().Should().Be("Draft");
        }

        // Saved while it was still valid; here it expires on the day it is posted.
        await RefusedAsync(Pharmacy.Owner, (await DraftAsync(Line(medicine, "E1", Date(Today), reason: "Supplier takes it back"))).Id, 422, "PROCUREMENT.BATCH_EXPIRED");
        await RefusedAsync(Manager, (await DraftAsync(Line(medicine, "E2"), Line(medicine, "e2", Date(Today.AddYears(3))))).Id, 422, "PROCUREMENT.BATCH_EXPIRY_CONFLICT");
        await RefusedAsync(Manager, (await DraftAsync()).Id, 422, "PROCUREMENT.RECEIPT_NO_LINES");
        await RefusedAsync(Keeper, (await DraftAsync(Line(medicine, "E3", Date(Today.AddDays(142)), reason: "Supplier takes it back"))).Id, 403, "PROCUREMENT.SHELF_LIFE_OVERRIDE_NOT_PERMITTED");

        var inactive = await DraftAsync(Line(withdrawn));
        await Pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{withdrawn}/deactivate", new { reason = "Withdrawn" });
        await RefusedAsync(Manager, inactive.Id, 422, "PROCUREMENT.MEDICINE_INACTIVE");
        var ofSupplier = Ok(await Keeper.PostAsync(Receipts, Receipt(supplier, Line(medicine))), 201);
        await DeactivateSupplierAsync(supplier);
        await RefusedAsync(Manager, ofSupplier.Id, 422, "PROCUREMENT.SUPPLIER_INACTIVE");
        (await PostAsync(Guid.NewGuid())).Status.Should().Be(404);
        (await CountAsync("inventory.batches", medicine)).Should().Be(0);
    }

    [Fact] // US-05-05-AC2, AC3 and edge cases, TS-05-023
    public async Task A_short_shelf_life_needs_a_reason_and_the_permission_of_the_user_who_posts()
    {
        var medicine = await MedicineAsync();
        var draft = await DraftAsync(Line(medicine, "S0", reason: "Not needed for this line"), Line(medicine, "S1", Date(Today.AddDays(142))));
        var refused = await PostAsync(draft.Id, Manager);
        (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.SHELF_LIFE_BELOW_MINIMUM"));
        (refused["shelfLife"][0].GetProperty("remainingDays").GetInt32(), refused["shelfLife"][0].GetProperty("minimumDays").GetInt32()).Should().Be((142, 180));
        Codes(refused, "lines[1].expiryDate").Should().Equal("PROCUREMENT.SHELF_LIFE_BELOW_MINIMUM");

        const string reason = "Supplier agreed to take back unsold units in March 2027";
        draft = Ok(await Keeper.PutAsync($"{Receipts}/{draft.Id}", Receipt(Line(medicine, "S0", reason: "Not needed for this line"), Line(medicine, "S1", Date(Today.AddDays(142)), reason: reason)), draft.ETag));
        var posted = Ok(await PostAsync(draft.Id, Manager));

        var line = Lines(posted)[1];
        (line.GetProperty("shelfLifeOverrideBy").GetGuid(), line.GetProperty("shelfLifeOverrideReason").GetString(), line.GetProperty("remainingShelfLifeDays").GetInt32()).Should().Be((Manager.Id, reason, 142));
        Lines(posted)[0].GetProperty("shelfLifeOverrideBy").ValueKind.Should().Be(JsonValueKind.Null);
        var audited = JsonSerializer.Deserialize<JsonElement>(await Pharmacy.ScalarAsync<string>(
            "SELECT after_json::text FROM platform.audit_logs WHERE action = 'PROCUREMENT.SHELF_LIFE_OVERRIDDEN' AND entity_id = @e", ("e", posted.Id))).GetProperty("lines");
        (audited.GetArrayLength(), audited[0].GetProperty("reason").GetString()).Should().Be((1, reason));

        // The setting at the time of the posting counts, and 0 switches the check off.
        draft = await DraftAsync(Line(medicine, "S2", Date(Today.AddDays(1))));
        var url = $"/api/v1/branches/{Pharmacy.BranchId}/settings";
        await SetAsync(url, "MinRemainingShelfLifeDaysOnReceipt", 0);
        try
        {
            Ok(await PostAsync(draft.Id));
        }
        finally
        {
            await SetAsync(url, "MinRemainingShelfLifeDaysOnReceipt", 180);
        }
    }

    [Fact] // US-05-07-AC1, AC5, TS-05-031, TS-05-033 (CS-11)
    public async Task A_reversal_takes_everything_back_once()
    {
        var (m1, m2) = (await MedicineAsync(20), await MedicineAsync(10));
        var posted = await PostedAsync(Line(m1), Line(m2, "C7", paid: 5, bonus: 0));
        var key = Guid.NewGuid().ToString();
        (await ReverseAsync(posted.Id, reason: "short")).FieldError("reason").Should().Be("PROCUREMENT.REASON_REQUIRED");
        (await ReverseAsync(posted.Id, Keeper)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await ReverseAsync((await DraftAsync()).Id)).Code.Should().Be("PROCUREMENT.RECEIPT_NOT_POSTED");

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => ReverseAsync(posted.Id, key: key)));

        answers.Select(a => a.Text).Distinct().Should().ContainSingle();
        var reversed = Ok(answers[0]);
        (reversed["status"].GetString(), reversed["reversalReason"].GetString(), reversed["reversedBy"].GetGuid(), reversed["number"].GetString()).Should().Be(("Reversed", Reason, Manager.Id, posted["number"].GetString()));
        (await Pharmacy.BalanceAsync(Batch(posted))).Should().Be((0, 0, 2L, "Depleted"));
        (await Pharmacy.BalanceAsync(Batch(posted, 1))).Should().Be((0, 0, 2L, "Depleted"));
        (await Pharmacy.MovementCountAsync(posted.Id)).Should().Be(4);
        (await Pharmacy.ScalarAsync<long>("SELECT sum(quantity_delta) FROM inventory.stock_movements WHERE source_document_id = @d AND type = 'ReceiptReversal'", ("d", posted.Id))).Should().Be(-270);
        (await Pharmacy.AuditCountAsync("PROCUREMENT.RECEIPT_REVERSED", posted.Id)).Should().Be(1);
        (await Pharmacy.ScalarAsync<decimal>("SELECT last_purchase_cost FROM catalog.medicines WHERE id = @m", ("m", m1))).Should().Be(4.4045m, "it is only for information");
        (await ReverseAsync(posted.Id, Pharmacy.Owner)).Code.Should().Be("PROCUREMENT.RECEIPT_NOT_POSTED");
        (await PostAsync(posted.Id)).Code.Should().Be("PROCUREMENT.RECEIPT_NOT_DRAFT");
    }

    [Fact] // US-05-07-AC2, E-09, TS-05-032
    public async Task A_receipt_whose_stock_is_partly_gone_is_not_reversed()
    {
        var medicine = await MedicineAsync();
        var posted = await PostedAsync(Line(medicine, "OK"), Line(medicine));
        (await SellAsync(Batch(posted, 1), 10)).Should().BeTrue();

        var refused = await ReverseAsync(posted.Id);

        (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.RECEIPT_QUANTITY_CONSUMED"));
        var line = refused["lines"][0];
        (line.GetProperty("lineId").GetGuid(), line.GetProperty("required").GetInt32(), line.GetProperty("available").GetInt32()).Should().Be((Lines(posted)[1].GetProperty("id").GetGuid(), 220, 210));
        (await ReadAsync(posted.Id)).Text.Should().Be(posted.Text);
        (await Pharmacy.MovementCountAsync(posted.Id)).Should().Be(2);

        await PostedAsync(Line(medicine)); // the units of a batch are interchangeable: with more of it the reversal is possible
        Ok(await ReverseAsync(posted.Id));
        (await Pharmacy.BalanceAsync(Batch(posted, 1))).OnHand.Should().Be(210);
    }

    [Fact] // US-05-07 edge case, TS-05-032
    public async Task Of_a_reversal_and_a_sale_at_the_same_moment_one_wins()
    {
        for (var i = 0; i < 8; i++)
        {
            var posted = await PostedAsync(Line(await MedicineAsync()));
            var reversal = ReverseAsync(posted.Id);
            var sale = SellAsync(Batch(posted), 1);

            var (reversed, sold) = (await reversal, await sale);

            reversed.Status.Should().Be(sold ? 422 : 200, reversed.Text);
            (await Pharmacy.BalanceAsync(Batch(posted))).OnHand.Should().Be(sold ? 219 : 0);
        }
    }

    [Fact] // US-05-07 (CS-10)
    public async Task A_failed_reversal_leaves_no_trace()
    {
        var posted = await PostedAsync(Line(await MedicineAsync()));

        await Pharmacy.AssertNoTraceAsync(["inventory.batch_balances", "inventory.stock_movements", "procurement.goods_receipts", "platform.audit_logs"], async () =>
        {
            var failed = await ReverseAsync(posted.Id);
            (await ReadAsync(posted.Id)).Text.Should().Be(posted.Text);
            if (failed.Status == 500) throw new InvalidOperationException("rolled back");
        });

        Ok(await ReverseAsync(posted.Id));
    }

    [Fact] // US-05-06-AC7, TS-05-030 (CS-07)
    public async Task Only_users_who_may_post_do_it_and_only_in_the_branch_of_the_receipt()
    {
        var draft = await DraftAsync(Line(await MedicineAsync()));

        (await PostAsync(draft.Id, await Pharmacy.UserAsync(SystemRoles.Accountant))).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        var elsewhere = $"/api/v1/branches/{Pharmacy.OtherBranchId}/goods-receipts/{draft.Id}";
        (await Keeper.PostAsync($"{elsewhere}/post", key: Guid.NewGuid().ToString())).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await Pharmacy.Owner.PostAsync($"{elsewhere}/post", key: Guid.NewGuid().ToString())).Status.Should().Be(404);
        (await Pharmacy.Owner.PostAsync($"{elsewhere}/reverse", new { reason = Reason }, key: Guid.NewGuid().ToString())).Status.Should().Be(404);
        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(0);
    }
}
