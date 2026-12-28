using System.Text.Json;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Inventory.Contracts;

namespace Pharmacy.IntegrationTests;

/// <summary>Base of the tests of returns to suppliers.</summary>
public abstract class SupplierReturnTest(TestPharmacy pharmacy) : ReceiptTest(pharmacy)
{
    protected string Returns { get; } = $"/api/v1/branches/{pharmacy.BranchId}/supplier-returns";

    protected static string Key() => Guid.NewGuid().ToString();

    /// <summary>Stock that came from <see cref="ReceiptTest.Supplier"/>.</summary>
    protected Task<Guid> StockAsync(Guid medicine, int onHand, int expiresIn = 365, decimal cost = 5, int reserved = 0, bool quarantined = false, Guid? supplier = null)
        => Pharmacy.BatchAsync(medicine, onHand, Today.AddDays(expiresIn), cost, reserved: reserved, quarantined: quarantined, supplier: supplier ?? Supplier);

    protected static object Back(Guid medicine, int quantity, Guid? batch = null) => new { medicineId = medicine, quantity, batchId = batch };

    protected object Body(params object[] lines) => new { supplierId = Supplier, reasonCode = "Damaged", lines };

    protected Task<ApiResponse> CreateAsync(object body, TestUser? user = null, string? key = null) => (user ?? Keeper).PostAsync(Returns, body, key: key ?? Key());

    protected async Task<ApiResponse> HoldAsync(params object[] lines) => Ok(await CreateAsync(Body(lines)), 201);

    protected Task<ApiResponse> PostReturnAsync(Guid id, string? key = null, string? ifMatch = null, TestUser? user = null, object? body = null) => (user ?? Manager).PostAsync($"{Returns}/{id}/post", body, ifMatch, key ?? Key());

    protected static (int, string?) Answer(ApiResponse response) => (response.Status, response.Code);

    protected static (Guid, int)[] Quantities(ApiResponse found) => [.. Lines(found).Select(l => (l.GetProperty("batchId").GetGuid(), l.GetProperty("quantity").GetInt32()))];

    protected static string?[] Modes(ApiResponse found) => [.. Lines(found).Select(l => l.GetProperty("selectionMode").GetString())];

    protected async Task<(int OnHand, int Reserved)> StockOfAsync(Guid batch)
    {
        var (onHand, reserved, _, _) = await Pharmacy.BalanceAsync(batch);
        return (onHand, reserved);
    }
}

/// <summary>US-05-16: the draft of a return and the stock it holds.</summary>
public sealed class SupplierReturnDraftTests(TestPharmacy pharmacy) : SupplierReturnTest(pharmacy)
{
    [Fact] // US-05-16-AC1, US-04-04-AC9, TS-05-069, TS-04-029; the numbers of AC1 with 4 of B1 available and the expired batch first
    public async Task A_draft_holds_the_first_batches_of_the_supplier_to_expire()
    {
        var medicine = await MedicineAsync();
        var b1 = await StockAsync(medicine, 5, 1, reserved: 1);
        var b2 = await StockAsync(medicine, 10, 80);
        var b3 = await StockAsync(medicine, 4, -20);
        var b4 = await StockAsync(medicine, 2, 90, quarantined: true);
        var b5 = await StockAsync(medicine, 10, 2, supplier: await SupplierAsync());

        var eligible = Ok(await Keeper.GetAsync($"{Returns}/eligible-batches?supplierId={Supplier}&medicineId={medicine}"))["items"].EnumerateArray().ToList();
        eligible.Select(b => (b.GetProperty("batchId").GetGuid(), b.GetProperty("available").GetInt32(), b.GetProperty("state").GetString())).Should().Equal(
            (b3, 4, "Expired"), (b1, 4, null), (b2, 10, null), (b4, 2, "Quarantined"));
        (await StockOfAsync(b1)).Should().Be((5, 1), "looking holds nothing");

        var draft = await HoldAsync(Back(medicine, 9));

        Quantities(draft).Should().Equal((b3, 4), (b1, 4), (b2, 1));
        Modes(draft).Should().OnlyContain(m => m == "Fefo");
        (draft["status"].GetString(), draft["number"].ValueKind, draft["totalValue"].GetDecimal()).Should().Be(("Draft", JsonValueKind.Null, 45.00m));
        foreach (var (batch, stock) in new[] { (b1, (5, 5)), (b2, (10, 1)), (b3, (4, 4)), (b4, (2, 0)), (b5, (10, 0)) })
        {
            (await StockOfAsync(batch)).Should().Be(stock);
        }

        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(0, "nothing has moved yet");
        (await Keeper.GetAsync($"{Returns}/{draft.Id}")).Text.Should().Be(draft.Text);
        var held = Ok(await Pharmacy.Owner.GetAsync($"{Url}/batches/{b2}"))["reservations"].EnumerateArray().Single();
        (held.GetProperty("documentType").GetString(), held.GetProperty("documentId").GetGuid(), held.GetProperty("quantity").GetInt32()).Should().Be(("SupplierReturn", draft.Id, 1));
        var own = Ok(await Keeper.GetAsync($"{Returns}/eligible-batches?supplierId={Supplier}&medicineId={medicine}&returnId={draft.Id}"))["items"].EnumerateArray();
        own.Select(b => b.GetProperty("available").GetInt32()).Should().Equal([4, 4, 10, 2], "an edit may use what the draft holds");
    }

    [Fact] // US-05-16-AC2, US-04-04-AC9, TS-05-070, FR-05-043
    public async Task Stock_that_cannot_go_back_is_refused_and_nothing_is_held()
    {
        var medicine = await MedicineAsync();
        var mine = await StockAsync(medicine, 5);
        var theirs = await StockAsync(medicine, 9, 5, supplier: await SupplierAsync());
        var unknownSupplier = await Pharmacy.BatchAsync(medicine, 9);
        var elsewhere = await Pharmacy.BatchAsync(medicine, 9, supplier: Supplier, branch: Pharmacy.OtherBranchId);
        var other = await StockAsync(await MedicineAsync(), 9);

        foreach (var (batch, reason) in new[] { (theirs, "WrongSupplier"), (unknownSupplier, "WrongSupplier"), (elsewhere, "WrongBranch"), (other, "WrongMedicine") })
        {
            var refused = await CreateAsync(Body(Back(medicine, 1), Back(medicine, 1, batch)), Manager);
            Answer(refused).Should().Be((422, "PROCUREMENT.RETURN_BATCH_SUPPLIER_MISMATCH"));
            refused["reason"].GetString().Should().Be(reason);
            Codes(refused, "lines[1].batchId").Should().Equal("PROCUREMENT.RETURN_BATCH_SUPPLIER_MISMATCH");
        }

        var tooMany = await CreateAsync(Body(Back(medicine, 6)));
        Answer(tooMany).Should().Be((422, "INVENTORY.INSUFFICIENT_STOCK"));
        Codes(tooMany, "lines[0].quantity").Should().Equal("INVENTORY.INSUFFICIENT_STOCK");
        tooMany["shortages"][0].GetProperty("sellable").GetInt32().Should().Be(5);
        Answer(await CreateAsync(Body(Back(medicine, 1, Guid.NewGuid())), Manager)).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await CreateAsync(Body(Back(Guid.NewGuid(), 1)))).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await CreateAsync(new { supplierId = Guid.NewGuid(), reasonCode = "Other", lines = new[] { Back(medicine, 1) } })).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await Keeper.GetAsync($"{Returns}/eligible-batches?medicineId={medicine}")).Should().Be((400, "COMMON.VALIDATION_FAILED"), "without a supplier there is nothing to choose from");

        await Db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT 1 FROM inventory.batch_balances WHERE batch_id = @b FOR UPDATE", ("b", mine));
            Answer(await CreateAsync(Body(Back(medicine, 1)))).Should().Be((503, "COMMON.LOCK_TIMEOUT"));
            return Result.Success();
        });
        (await StockOfAsync(mine)).Should().Be((5, 0));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.supplier_returns WHERE supplier_id = @s", ("s", Supplier))).Should().Be(0);
    }

    [Fact] // VR-05-027
    public async Task Every_wrong_field_is_reported()
    {
        var medicine = await MedicineAsync();
        var wrong = await CreateAsync(new { reasonCode = "Bored", notes = new string('x', 1001), lines = new object?[] { Back(medicine, 0), Back(medicine, 1_000_001), null } });

        Answer(wrong).Should().Be((400, "COMMON.VALIDATION_FAILED"));
        wrong["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("supplierId", "reasonCode", "notes", "lines[0].quantity", "lines[1].quantity", "lines[2].medicineId", "lines[2].quantity");
        Answer(await CreateAsync(Body())).Should().Be((422, "PROCUREMENT.RETURN_NO_LINES"));
        Codes(await CreateAsync(Body([.. Enumerable.Repeat(Back(medicine, 1), 201)])), "lines").Should().Equal("PROCUREMENT.LINE_LIMIT_EXCEEDED");
        Answer(await Keeper.PostAsync(Returns, Body(Back(medicine, 1)))).Should().Be((400, "COMMON.IDEMPOTENCY_KEY_REQUIRED"));
    }

    [Fact] // FR-05-042
    public async Task Two_hundred_lines_are_one_draft()
    {
        var medicines = await Pharmacy.MedicinesAsync(200);
        foreach (var medicine in medicines)
        {
            await StockAsync(medicine, 3);
        }

        Lines(await HoldAsync([.. medicines.Select(m => Back(m, 2))])).Should().HaveCount(200);
    }

    [Fact] // FR-05-042: editing and discarding change what is held in the same transaction
    public async Task Editing_replaces_what_is_held_and_discarding_gives_it_back()
    {
        var (m1, m2) = (await MedicineAsync(), await MedicineAsync());
        var (a, b, c) = (await StockAsync(m1, 5, 40), await StockAsync(m1, 10, 80), await StockAsync(m2, 7));
        var draft = await HoldAsync(Back(m1, 5));
        var path = $"{Returns}/{draft.Id}";

        var changed = Ok(await Keeper.PutAsync(path, Body(Back(m1, 15), Back(m2, 1)), draft.ETag));
        Quantities(changed).Should().Equal([(a, 5), (b, 10), (c, 1)], "what the draft held was free for its own edit");
        Answer(await Keeper.PutAsync(path, Body(Back(m2, 2)), draft.ETag)).Should().Be((412, "COMMON.CONCURRENCY_CONFLICT"));
        Answer(await Keeper.PutAsync(path, Body(Back(m2, 2)))).Should().Be((428, "COMMON.PRECONDITION_REQUIRED"));
        Answer(await Keeper.PutAsync(path, Body(Back(m2, 8)), changed.ETag)).Should().Be((422, "INVENTORY.INSUFFICIENT_STOCK"));
        (await StockOfAsync(a), await StockOfAsync(b), await StockOfAsync(c)).Should().Be(((5, 5), (10, 10), (7, 1)), "a refused edit changes nothing");
        Ok(await Keeper.GetAsync(path)).Text.Should().Be(changed.Text);

        var other = await SupplierAsync();
        var d = await StockAsync(m1, 3, 10, supplier: other);
        var moved = Ok(await Keeper.PutAsync(path, new { supplierId = other, reasonCode = "Recall", notes = "Letter 12", lines = new[] { Back(m1, 2) } }, changed.ETag));
        (moved["supplier"].GetProperty("id").GetGuid(), moved["reasonCode"].GetString(), moved["notes"].GetString()).Should().Be((other, "Recall", "Letter 12"));
        (await StockOfAsync(a), await StockOfAsync(b), await StockOfAsync(c), await StockOfAsync(d)).Should().Be(((5, 0), (10, 0), (7, 0), (3, 2)));

        (await Keeper.DeleteAsync(path)).Status.Should().Be(204);
        (await StockOfAsync(d)).Should().Be((3, 0));
        Answer(await Keeper.GetAsync(path)).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await Keeper.DeleteAsync(path)).Should().Be((404, "COMMON.NOT_FOUND"));
    }

    [Fact] // BR-05-018, FR-04-024: the storekeeper may not choose batches, the manager may
    public async Task Another_batch_than_the_first_to_expire_needs_the_permission()
    {
        var medicine = await MedicineAsync();
        var (first, second, third) = (await StockAsync(medicine, 5, 40), await StockAsync(medicine, 5, 80), await StockAsync(medicine, 5, 120));

        Modes(await HoldAsync(Back(medicine, 2, second), Back(medicine, 5, first))).Should().Equal(["Fefo", "Fefo"], "that is what the rule takes");
        Answer(await CreateAsync(Body(Back(medicine, 1, third)))).Should().Be((403, "INVENTORY.FEFO_OVERRIDE_NOT_PERMITTED"));
        var chosen = Ok(await CreateAsync(Body(Back(medicine, 1), Back(medicine, 2, third)), Manager), 201);
        Quantities(chosen).Should().Equal((second, 1), (third, 2));
        Modes(chosen).Should().Equal("Fefo", "Manual");
        (await Pharmacy.AuditCountAsync("INVENTORY.FEFO_OVERRIDDEN", third)).Should().Be(1);

        // The choice of the manager stays when the storekeeper changes something else, but it cannot be extended.
        var path = $"{Returns}/{chosen.Id}";
        Answer(await Keeper.PutAsync(path, Body(Back(medicine, 1), Back(medicine, 3, third)), chosen.ETag)).Should().Be((403, "INVENTORY.FEFO_OVERRIDE_NOT_PERMITTED"));
        Modes(Ok(await Keeper.PutAsync(path, Body(Back(medicine, 2), Back(medicine, 2, third)), chosen.ETag))).Should().Equal("Fefo", "Manual");
        (await Pharmacy.AuditCountAsync("INVENTORY.FEFO_OVERRIDDEN", third)).Should().Be(1);
        Answer(await CreateAsync(Body(Back(medicine, 4, third)), Manager)).Should().Be((422, "INVENTORY.INSUFFICIENT_STOCK"), "a chosen batch covers its whole line");
    }

    [Fact] // US-05-02-AC3, US-05-16-AC1, FR-05-006, E-14
    public async Task An_inactive_supplier_still_gets_stock_back()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 5);
        await DeactivateSupplierAsync(Supplier);
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @m", ("m", medicine));

        var posted = Ok(await PostReturnAsync((await HoldAsync(Back(medicine, 5))).Id));

        posted["supplier"].GetProperty("status").GetString().Should().Be("Inactive");
        (await StockOfAsync(batch)).Should().Be((0, 0));
    }

    [Fact] // the quick choice of the editor: expired and near-expiry stock of the supplier
    public async Task Expiring_stock_of_the_supplier_is_found_for_all_medicines()
    {
        var (m1, m2) = (await MedicineAsync(), await MedicineAsync());
        var (near, expired) = (await StockAsync(m1, 5, 30), await StockAsync(m2, 4, -3));
        await StockAsync(m1, 9, 300);
        await StockAsync(m2, 9, 10, supplier: await SupplierAsync());

        var found = Ok(await Keeper.GetAsync($"{Returns}/eligible-batches?supplierId={Supplier}&expiring=true"))["items"].EnumerateArray().ToList();

        found.Select(b => (b.GetProperty("batchId").GetGuid(), b.GetProperty("medicine").GetProperty("id").GetGuid())).Should().Equal((expired, m2), (near, m1));
        Modes(await HoldAsync(Back(m1, 5), Back(m2, 4))).Should().OnlyContain(m => m == "Fefo", "everything until a date is what the rule takes first");
    }

    [Fact] // US-04-14: a label can be corrected while a draft holds the batch
    public async Task The_draft_shows_the_present_label_of_a_batch()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 5);
        var draft = await HoldAsync(Back(medicine, 2));
        var view = await Pharmacy.Owner.GetAsync($"{Url}/batches/{batch}");
        Ok(await Pharmacy.Owner.PatchAsync($"{Url}/batches/{batch}/metadata", new { batchNumber = "RIGHT-1", reason = "Typing mistake in the number" }, view.ETag));

        Lines(await Keeper.GetAsync($"{Returns}/{draft.Id}"))[0].GetProperty("batchNumber").GetString().Should().Be("RIGHT-1");
        (await StockOfAsync(batch)).Should().Be((5, 2));
    }

    [Fact] // US-05-16-AC3, US-05-17-AC3, TS-05-071, TS-05-075 (CS-07)
    public async Task Roles_and_branches_are_checked()
    {
        var medicine = await MedicineAsync();
        await StockAsync(medicine, 5);
        var draft = await HoldAsync(Back(medicine, 1));
        var (cashier, accountant, stranger) = (await Pharmacy.UserAsync(SystemRoles.Cashier), await Pharmacy.UserAsync(SystemRoles.Accountant), await Pharmacy.UserAsync(SystemRoles.Manager, false, Pharmacy.OtherBranchId));

        Ok(await accountant.GetAsync($"{Returns}/{draft.Id}"));
        foreach (var refused in new[] { await cashier.GetAsync(Returns), await cashier.GetAsync($"{Returns}/{draft.Id}"), await CreateAsync(Body(Back(medicine, 1)), accountant), await PostReturnAsync(draft.Id, user: Keeper), await PostReturnAsync(draft.Id, user: accountant), await accountant.DeleteAsync($"{Returns}/{draft.Id}") })
        {
            Answer(refused).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        }

        foreach (var refused in new[] { await stranger.GetAsync($"{Returns}/{draft.Id}"), await PostReturnAsync(draft.Id, user: stranger) })
        {
            Answer(refused).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));
            refused.Text.Should().NotContain("totalValue");
        }

        // The number of a return is no way around the branch either.
        Answer(await stranger.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/supplier-returns/{draft.Id}")).Should().Be((404, "COMMON.NOT_FOUND"));
    }

    [Fact]
    public async Task The_list_is_filtered_and_shows_drafts_first()
    {
        var (m1, m2) = (await MedicineAsync(), await MedicineAsync());
        await StockAsync(m1, 50);
        await StockAsync(m2, 50);
        var posted = Ok(await PostReturnAsync((await HoldAsync(Back(m1, 1), Back(m2, 1))).Id));
        var draft = Ok(await CreateAsync(new { supplierId = Supplier, reasonCode = "Recall", lines = new[] { Back(m2, 2) } }), 201);
        async Task<Guid[]> List(string filter) => [.. Ok(await Keeper.GetAsync($"{Returns}?supplierId={Supplier}&{filter}"))["items"].EnumerateArray().Select(r => r.GetProperty("id").GetGuid())];

        (await List("")).Should().Equal(draft.Id, posted.Id);
        (await List("status=Posted")).Should().Equal(posted.Id);
        (await List("reasonCode=Recall")).Should().Equal(draft.Id);
        (await List($"medicineId={m1}")).Should().Equal(posted.Id);
        (await List($"number={posted["number"].GetString()![^6..]}")).Should().Equal(posted.Id);
        (await List($"from={Date(Today)}&to={Date(Today)}")).Should().Equal(posted.Id);
        (await List($"to={Date(Today.AddDays(-1))}")).Should().BeEmpty();
        Codes(await Keeper.GetAsync($"{Returns}?status=Open&reasonCode=Bored&from=2026-02-01&to=2026-01-01"), "status").Should().Equal("COMMON.INVALID_ENUM");
    }
}

/// <summary>What a draft holds cannot leave in any other way (BR-05-019, INV-05), and no other posting fails with a 500 because of it.</summary>
public sealed class ReservedStockTests(TestPharmacy pharmacy) : SupplierReturnTest(pharmacy)
{
    [Fact] // FR-04-005, FR-04-008, BR-04-015, FR-04-040
    public async Task Nobody_else_can_take_held_stock()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 10);
        await HoldAsync(Back(medicine, 8));
        var context = await Pharmacy.StockContextAsync();

        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 3))).Failure!.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 3, batch))).Failure!.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
        foreach (var (path, body) in new (string, object)[]
        {
            ("write-offs", new { type = "Damaged", lines = new[] { new { batchId = batch, quantity = 3, note = "Broken during delivery" } } }),
            ("adjustments", new { lines = new[] { new { batchId = batch, direction = "Decrease", quantity = 3, reasonCode = "TheftOrLoss" } } }),
            ("adjustments", new { lines = new[] { new { batchId = batch, newBatch = new { batchNumber = "OTHER-1" }, quantity = 3, reasonCode = "Reclassification" } } }),
        })
        {
            var draft = Ok(await Pharmacy.Owner.PostAsync($"{Url}/{path}", body), 201);
            Answer(await Pharmacy.Owner.PostAsync($"{Url}/{path}/{draft.Id}/submit", key: Key())).Should().Be((409, "INVENTORY.INSUFFICIENT_STOCK"), path);
        }

        (await StockOfAsync(batch)).Should().Be((10, 8));
        (await Pharmacy.SellAsync(context, StockData.Line(medicine, 2))).Failure.Should().BeNull("the rest is for sale");
        (await StockOfAsync(batch)).Should().Be((8, 8));
        var row = Ok(await Pharmacy.Owner.GetAsync($"{Url}/batches/{batch}"));
        (row["onHand"].GetInt32(), row["reserved"].GetInt32(), row["sellable"].GetInt32(), row["saleEligible"].GetBoolean()).Should().Be((8, 8, 0, false));
    }

    [Fact] // SPEC-05 E-10, BR-05-012
    public async Task A_receipt_is_not_reversed_while_a_return_holds_its_stock()
    {
        var medicine = await MedicineAsync();
        var receipt = Ok(await Keeper.PostAsync($"{Receipts}/{(await DraftAsync(Line(medicine))).Id}/post", key: Key()));
        var draft = await HoldAsync(Back(medicine, 20));
        Task<ApiResponse> Reverse() => Manager.PostAsync($"{Receipts}/{receipt.Id}/reverse", new { reason = "Entered twice by mistake" }, key: Key());

        Answer(await Reverse()).Should().Be((409, "INVENTORY.RESERVATION_CONFLICT"));
        (await StockOfAsync(Quantities(draft)[0].Item1)).Should().Be((220, 20));
        (await Keeper.DeleteAsync($"{Returns}/{draft.Id}")).Status.Should().Be(204);
        Ok(await Reverse());
    }

    [Fact] // a write-off that waits for approval and a return that comes in between
    public async Task An_approval_that_comes_too_late_is_refused()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 10, -2, cost: 500);
        var writeOff = Ok(await Pharmacy.Owner.PostAsync($"{Url}/write-offs", new { type = "Expired", lines = new[] { new { batchId = batch, quantity = 10 } } }), 201);
        Ok(await Pharmacy.Owner.PostAsync($"{Url}/write-offs/{writeOff.Id}/submit", key: Key()))["status"].GetString().Should().Be("PendingApproval");
        var draft = await HoldAsync(Back(medicine, 4));

        Answer(await Manager.PostAsync($"{Url}/write-offs/{writeOff.Id}/approve", key: Key())).Should().Be((409, "INVENTORY.INSUFFICIENT_STOCK"));

        // The prefilled write-off leaves out what goes back to the supplier.
        var prefilled = await Pharmacy.Owner.GetAsync($"{Url}/write-offs/{Ok(await Pharmacy.Owner.PostAsync($"{Url}/write-offs/expired-prefill"), 201).Id}");
        Lines(prefilled).Single(l => l.GetProperty("batchId").GetGuid() == batch).GetProperty("quantity").GetInt32().Should().Be(6);
        Ok(await PostReturnAsync(draft.Id));
        (await StockOfAsync(batch)).Should().Be((6, 0));
    }

    [Fact] // US-04-18, INV-05
    public async Task The_reconciliation_knows_who_holds_the_stock()
    {
        async Task<(string, string)[]> FindingsAsync(Guid batch)
        {
            var run = Ok(await Pharmacy.Owner.PostAsync("/api/v1/inventory/reconciliation-runs"), 201);
            return [.. Ok(await Pharmacy.Owner.GetAsync($"/api/v1/inventory/reconciliation-runs/{run.Id}/findings"))["items"].EnumerateArray().Where(f => f.GetProperty("batchId").GetGuid() == batch)
                .Select(f => (f.GetProperty("checkCode").GetString()!, f.GetProperty("expectedValue").GetString()! + "/" + f.GetProperty("actualValue").GetString()))];
        }

        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 10);
        await HoldAsync(Back(medicine, 3));
        await HoldAsync(Back(medicine, 4));
        (await FindingsAsync(batch)).Should().BeEmpty();

        await Pharmacy.ExecuteAsync("UPDATE inventory.batch_balances SET reserved = 9 WHERE batch_id = @b", ("b", batch));
        (await FindingsAsync(batch)).Should().Equal(("RESERVED_SUM", "7/9"));
        await Pharmacy.ExecuteAsync("UPDATE inventory.batch_balances SET reserved = 7 WHERE batch_id = @b", ("b", batch));
    }

    [Fact] // CS-01: sales, drafts and discards of the same batches at the same moment
    public async Task A_rush_of_sales_and_returns_never_takes_a_unit_twice()
    {
        var (m1, m2) = (await MedicineAsync(), await MedicineAsync());
        Guid[] batches = [await StockAsync(m1, 30, 60), await StockAsync(m1, 30, 90), await StockAsync(m2, 60, 60)];
        var context = await Pharmacy.StockContextAsync();

        var sales = Enumerable.Range(0, 10).Select(async i =>
        {
            var sold = await Pharmacy.SellAsync(context, i % 2 == 0 ? [StockData.Line(m1, 5), StockData.Line(m2, 5, key: "L2")] : [StockData.Line(m2, 5), StockData.Line(m1, 5, key: "L2")]);
            sold.Failure?.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
            return sold.Failure is null ? 5 : 0;
        }).ToList();
        var returns = Enumerable.Range(0, 10).Select(async Task<(int Held, int Gone)> (i) =>
        {
            var draft = await CreateAsync(i % 2 == 0 ? Body(Back(m1, 6), Back(m2, 6)) : Body(Back(m2, 6), Back(m1, 6)));
            draft.Status.Should().BeOneOf([201, 422], draft.Text);
            if (draft.Status == 422)
            {
                draft.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
                return (0, 0);
            }

            if (i % 3 == 0)
            {
                (await Keeper.DeleteAsync($"{Returns}/{draft.Id}")).Status.Should().Be(204);
                return (0, 0);
            }

            if (i % 3 == 1)
            {
                Ok(await PostReturnAsync(draft.Id));
                return (0, 6);
            }

            return (6, 0);
        }).ToList();
        var (sold, back) = (await Task.WhenAll(sales), await Task.WhenAll(returns));

        var stock = await Task.WhenAll(batches.Select(StockOfAsync));
        var left = 60 - sold.Sum() - back.Sum(r => r.Gone);
        (stock[0].OnHand + stock[1].OnHand, stock[2].OnHand).Should().Be((left, left));
        (stock[0].Reserved + stock[1].Reserved, stock[2].Reserved).Should().Be((back.Sum(r => r.Held), back.Sum(r => r.Held)));
        (sold.Sum() + back.Sum(r => r.Gone)).Should().BeGreaterThan(0);
    }

    [Fact] // the last units are held or sold, never both
    public async Task The_last_unit_goes_to_a_sale_or_to_a_return()
    {
        var context = await Pharmacy.StockContextAsync();
        foreach (var medicine in await Pharmacy.MedicinesAsync(15))
        {
            var batch = await StockAsync(medicine, 1);
            var (sale, draft) = (Pharmacy.SellAsync(context, StockData.Line(medicine, 1)), CreateAsync(Body(Back(medicine, 1))));
            var (sold, held) = ((await sale).Failure is null, (await draft).Status == 201);

            (sold ^ held).Should().BeTrue();
            (await StockOfAsync(batch)).Should().Be(sold ? (0, 0) : (1, 1));
        }
    }
}

/// <summary>US-05-17: posting a return with its debit note.</summary>
public sealed class SupplierReturnPostingTests(TestPharmacy pharmacy) : SupplierReturnTest(pharmacy)
{
    private Task<decimal> DebtAsync() => Pharmacy.ScalarAsync<decimal>("SELECT COALESCE(sum(credit - debit), 0) FROM procurement.supplier_ledger_entries WHERE supplier_id = @s", ("s", Supplier));

    [Fact] // US-05-17-AC1, TS-05-073, TS-05-082, FR-05-044, SAC-05-04, SAC-05-08
    public async Task Posting_takes_the_stock_and_writes_a_debit_note_once()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 12, cost: 12.5m);
        var draft = await HoldAsync(Back(medicine, 10));
        var key = Key();

        var posted = Ok(await PostReturnAsync(draft.Id, key, draft.ETag));

        posted["number"].GetString().Should().MatchRegex($"^CAI01-SRT-{Today.Year}-[0-9]{{6}}$");
        (posted["status"].GetString(), posted["totalValue"].GetDecimal(), posted["businessDate"].GetString(), posted["postedBy"].GetGuid()).Should().Be(("Posted", 125.00m, Date(Today), Manager.Id));
        (await Pharmacy.BalanceAsync(batch)).Should().Be((2, 0, 2L, "Active"));
        await using var s = await new Db(Pharmacy.ConnectionString).OpenAsync();
        (await s.QueryAsync("SELECT type, source_document_type, quantity_delta, unit_cost, source_line_id FROM inventory.stock_movements WHERE source_document_id = @d",
            r => (r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetDecimal(3), r.GetGuid(4)), ("d", draft.Id))).Should().Equal(("SupplierReturn", "SupplierReturn", -10, 12.5m, Lines(posted)[0].GetProperty("id").GetGuid()));
        (await s.QueryAsync("SELECT entry_type, debit, credit, source_document_type, document_number FROM procurement.supplier_ledger_entries WHERE source_document_id = @d",
            r => (r.GetString(0), r.GetDecimal(1), r.GetDecimal(2), r.GetString(3), r.GetString(4)), ("d", draft.Id))).Should().Equal(("DebitNote", 125.00m, 0m, "SupplierReturn", posted["number"].GetString()!));
        (await DebtAsync()).Should().Be(-125.00m);
        (await Pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_RETURN_POSTED", draft.Id)).Should().Be(1);
        var card = Ok(await Pharmacy.Owner.GetAsync($"{Url}/movements?batchId={batch}&type=SupplierReturn"))["items"][0];
        card.GetProperty("sourceDocumentNumber").GetString().Should().Be(posted["number"].GetString());

        Ok(await PostReturnAsync(draft.Id, key, draft.ETag)).Text.Should().Be(posted.Text, "a repeated request gets the same answer");
        Answer(await PostReturnAsync(draft.Id, key, body: new { other = true })).Should().Be((422, "COMMON.IDEMPOTENCY_KEY_REUSED")); // US-05-17-AC2
        foreach (var late in new[] { await PostReturnAsync(draft.Id), await Keeper.PutAsync($"{Returns}/{draft.Id}", Body(Back(medicine, 1)), posted.ETag), await Keeper.DeleteAsync($"{Returns}/{draft.Id}") })
        {
            Answer(late).Should().Be((409, "PROCUREMENT.RETURN_NOT_DRAFT"));
        }

        (await StockOfAsync(batch)).Should().Be((2, 0));
        (await DebtAsync()).Should().Be(-125.00m);
    }

    [Fact] // BR-04-014 and BR-G-28 for returns: whoever wrote a part of the draft may not post controlled medicines
    public async Task Controlled_medicines_need_a_second_person()
    {
        var medicine = (await Pharmacy.MedicineAsync(new { prescriptionClass = "Controlled" })).Id;
        var batch = await StockAsync(medicine, 10);
        var (editor, last) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.UserAsync(SystemRoles.Manager));
        var draft = Ok(await CreateAsync(Body(Back(medicine, 1)), Pharmacy.Owner), 201);
        var path = $"{Returns}/{draft.Id}";
        draft["needsAnotherPerson"].GetBoolean().Should().BeTrue();
        var edited = Ok(await editor.PutAsync(path, Body(Back(medicine, 2)), draft.ETag));
        edited = Ok(await editor.PutAsync(path, Body(Back(medicine, 3)), edited.ETag));
        edited = Ok(await last.PutAsync(path, Body(Back(medicine, 4)), edited.ETag));
        edited["editedBy"].EnumerateArray().Select(u => u.GetGuid()).Should().Equal([editor.Id, last.Id], "everybody once");

        foreach (var writer in new[] { Pharmacy.Owner, editor, last })
        {
            Ok(await writer.GetAsync(path))["needsAnotherPerson"].GetBoolean().Should().BeTrue();
            Answer(await PostReturnAsync(draft.Id, user: writer)).Should().Be((403, "PROCUREMENT.RETURN_SECOND_PERSON_REQUIRED"));
        }

        (await StockOfAsync(batch)).Should().Be((10, 4));
        (await DebtAsync()).Should().Be(0);
        Ok(await Manager.GetAsync(path))["needsAnotherPerson"].GetBoolean().Should().BeFalse();
        Ok(await PostReturnAsync(draft.Id))["needsAnotherPerson"].GetBoolean().Should().BeFalse();
        (await StockOfAsync(batch)).Should().Be((6, 0));
    }

    [Fact] // the classification at the moment of the posting counts
    public async Task A_medicine_that_became_controlled_after_the_draft_needs_a_second_person()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 10);
        async Task ClassifyAsync(string prescriptionClass)
        {
            var url = $"{CatalogData.Medicines}/{medicine}";
            Ok(await Pharmacy.Owner.PutAsync(url + "/classification", new { prescriptionClass, reason = "Decree of the ministry" }, (await Pharmacy.Owner.GetAsync(url)).ETag));
        }

        var draft = Ok(await CreateAsync(Body(Back(medicine, 4)), Manager), 201);
        draft["needsAnotherPerson"].GetBoolean().Should().BeFalse();
        await ClassifyAsync("Controlled");
        Answer(await PostReturnAsync(draft.Id, ifMatch: draft.ETag)).Should().Be((403, "PROCUREMENT.RETURN_SECOND_PERSON_REQUIRED"));
        (await StockOfAsync(batch)).Should().Be((10, 4));

        await ClassifyAsync("OTC");
        Ok(await PostReturnAsync(draft.Id)); // without controlled medicines one person is enough
        (await StockOfAsync(batch)).Should().Be((6, 0));
    }

    [Fact] // BR-05-020: each batch is rounded, then added
    public async Task The_value_is_the_sum_of_rounded_batches()
    {
        var medicine = await MedicineAsync();
        await StockAsync(medicine, 1, 10, cost: 0.125m);
        await StockAsync(medicine, 1, 20, cost: 0.125m);
        await StockAsync(medicine, 3, 30, cost: 4.4045m);

        var posted = Ok(await PostReturnAsync((await HoldAsync(Back(medicine, 5))).Id));

        Lines(posted).Select(l => l.GetProperty("lineValue").GetDecimal()).Should().Equal(0.13m, 0.13m, 13.21m);
        posted["totalValue"].GetDecimal().Should().Be(13.47m);
        (await DebtAsync()).Should().Be(-13.47m);
    }

    [Fact]
    public async Task Free_goods_go_back_without_a_value()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 5, cost: 0);

        var posted = Ok(await PostReturnAsync((await HoldAsync(Back(medicine, 5))).Id));

        posted["totalValue"].GetDecimal().Should().Be(0);
        (await StockOfAsync(batch)).Should().Be((0, 0));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.supplier_ledger_entries WHERE source_document_id = @d AND debit = 0 AND credit = 0", ("d", posted.Id))).Should().Be(1);
    }

    [Fact] // US-05-17-AC2, TS-05-074 (CS-10)
    public async Task A_failure_at_any_write_leaves_the_draft_and_no_trace()
    {
        var medicine = await MedicineAsync();
        await StockAsync(medicine, 5);
        await StockAsync(medicine, 5, 90);
        var before = Ok(await PostReturnAsync((await HoldAsync(Back(medicine, 1))).Id));
        var draft = await HoldAsync(Back(medicine, 7));
        var key = Key();

        await Pharmacy.AssertNoTraceAsync(
            ["platform.idempotency_records", "inventory.batch_balances", "inventory.stock_movements", "procurement.supplier_ledger_entries", "org.document_sequences", "platform.audit_logs", "procurement.supplier_returns"],
            async () =>
            {
                var failed = await PostReturnAsync(draft.Id, key);
                (await Keeper.GetAsync($"{Returns}/{draft.Id}")).Text.Should().Be(draft.Text);
                if (failed.Status == 500) throw new InvalidOperationException("rolled back");
            });

        static int Number(ApiResponse r) => int.Parse(r["number"].GetString()![^6..], System.Globalization.CultureInfo.InvariantCulture);
        Number(Ok(await PostReturnAsync(draft.Id, key))).Should().Be(Number(before) + 1, "the failed attempts used no number");
    }

    [Fact] // the draft and what it holds are saved together (CS-10)
    public async Task A_failed_save_holds_nothing()
    {
        var medicine = await MedicineAsync();
        await StockAsync(medicine, 5);
        var draft = await HoldAsync(Back(medicine, 1));

        await Pharmacy.AssertNoTraceAsync(["inventory.batch_balances", "inventory.stock_reservations", "procurement.supplier_return_lines", "procurement.supplier_returns"], async () =>
        {
            var (created, changed) = (await CreateAsync(Body(Back(medicine, 2))), await Keeper.PutAsync($"{Returns}/{draft.Id}", Body(Back(medicine, 3)), draft.ETag));
            if ((created.Status, changed.Status) == (500, 500)) throw new InvalidOperationException("rolled back");
        });
    }

    [Fact] // CS-11: one key or many keys at the same moment
    public async Task A_return_is_saved_and_posted_once()
    {
        var medicine = await MedicineAsync();
        var batch = await StockAsync(medicine, 50);
        var key = Key();
        var body = Body(Back(medicine, 5));

        var created = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => CreateAsync(body, key: key)));
        created.Should().OnlyContain(r => r.Status == 201).And.OnlyContain(r => r.Id == created[0].Id);
        (await StockOfAsync(batch)).Should().Be((50, 5));

        var posted = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => PostReturnAsync(created[0].Id, i < 4 ? key[..^1] + (key[^1] == '0' ? '1' : '0') : Key())));
        posted.Count(r => r.Status == 200).Should().BeOneOf(1, 4);
        posted.Where(r => r.Status != 200).Should().OnlyContain(r => r.Code == "PROCUREMENT.RETURN_NOT_DRAFT");
        (await StockOfAsync(batch)).Should().Be((45, 0));
        (await DebtAsync()).Should().Be(-25);
    }

    [Fact] // one of them wins, and the stock is what the winner says
    public async Task Posting_editing_and_discarding_run_one_after_the_other()
    {
        for (var i = 0; i < 8; i++)
        {
            var medicine = await MedicineAsync();
            var batch = await StockAsync(medicine, 10);
            var draft = await HoldAsync(Back(medicine, 4));
            var path = $"{Returns}/{draft.Id}";

            var (post, edit, discard) = (PostReturnAsync(draft.Id, ifMatch: draft.ETag), Keeper.PutAsync(path, Body(Back(medicine, 6)), draft.ETag), i % 2 == 0 ? Keeper.DeleteAsync(path) : Keeper.GetAsync(path));
            var (posted, edited, discarded) = ((await post).Status, (await edit).Status, (await discard).Status == 204);

            posted.Should().BeOneOf(200, 404, 412);
            edited.Should().BeOneOf(200, 404, 409, 412);
            (await StockOfAsync(batch)).Should().Be(posted == 200 ? (6, 0) : discarded ? (10, 0) : (10, 6));
        }
    }
}
