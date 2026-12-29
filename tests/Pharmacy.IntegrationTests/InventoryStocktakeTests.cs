using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.IntegrationTests;

/// <summary>Base of the stocktake tests. The keeper counts without knowing the numbers of the system; the manager approves.</summary>
public abstract class StocktakeTest(TestPharmacy pharmacy) : ReceiptTest(pharmacy)
{
    protected const string Reason = "Variance above 20 units, recount shelf 3";

    protected string Stocktakes { get; } = $"/api/v1/branches/{pharmacy.BranchId}/inventory/stocktakes";

    protected static string Key() => Guid.NewGuid().ToString();

    protected static (int, string?) Answer(ApiResponse response) => (response.Status, response.Code);

    protected async Task<ApiResponse> DraftAsync(params Guid[] medicines) => Ok(await Keeper.PostAsync(Stocktakes, new { type = "Cycle", medicineIds = medicines }), 201);

    protected Task<ApiResponse> StartAsync(ApiResponse draft, TestUser? user = null) => (user ?? Keeper).PostAsync($"{Stocktakes}/{draft.Id}/start", ifMatch: draft.ETag);

    /// <summary>A running count of these medicines.</summary>
    protected async Task<ApiResponse> StartedAsync(params Guid[] medicines) => Ok(await StartAsync(await DraftAsync(medicines)));

    protected async Task<JsonElement[]> LinesAsync(Guid stocktake, TestUser? user = null, string query = "") => [.. Ok(await (user ?? Keeper).GetAsync($"{Stocktakes}/{stocktake}/lines?pageSize=100{query}"))["items"].EnumerateArray()];

    protected Task<Guid> LineOfAsync(Guid stocktake, Guid batch) => Pharmacy.ScalarAsync<Guid>("SELECT id FROM inventory.stocktake_lines WHERE stocktake_id = @s AND batch_id = @b", ("s", stocktake), ("b", batch));

    protected async Task<ApiResponse> CountAsync(Guid stocktake, Guid batch, int quantity, DateTimeOffset? at = null, TestUser? user = null)
        => await (user ?? Keeper).PutAsync($"{Stocktakes}/{stocktake}/lines/{await LineOfAsync(stocktake, batch)}", new { countedQuantity = quantity, countedAt = at });

    protected Task<ApiResponse> AddAsync(Guid stocktake, Guid medicine, string number, int quantity, DateOnly? expiry = null, decimal? cost = null, TestUser? user = null)
        => (user ?? Keeper).PostAsync($"{Stocktakes}/{stocktake}/lines", new { medicineId = medicine, batchNumber = number, expiry = Date(expiry ?? Today.AddYears(1)), countedQuantity = quantity, unitCost = cost });

    protected async Task<ApiResponse> SubmitAsync(Guid stocktake, TestUser? user = null) => await (user ?? Keeper).PostAsync($"{Stocktakes}/{stocktake}/submit", ifMatch: (await Keeper.GetAsync($"{Stocktakes}/{stocktake}")).ETag);

    protected Task<ApiResponse> ApproveAsync(Guid stocktake, string? key = null, TestUser? user = null, string? ifMatch = null) => (user ?? Manager).PostAsync($"{Stocktakes}/{stocktake}/approve", ifMatch: ifMatch, key: key ?? Key());

    /// <summary>Moves the start into the past, so that the test can put sales and counts at chosen times after it.</summary>
    protected async Task<DateTimeOffset> StartedHoursAgoAsync(Guid stocktake, int hours)
    {
        await Pharmacy.ExecuteAsync("""
            UPDATE inventory.stocktakes SET started_at = started_at - make_interval(hours => @h) WHERE id = @s;
            UPDATE inventory.stocktake_lines SET snapshot_at = snapshot_at - make_interval(hours => @h) WHERE stocktake_id = @s;
            """, ("s", stocktake), ("h", hours));
        return new DateTimeOffset(await Pharmacy.ScalarAsync<DateTime>("SELECT started_at FROM inventory.stocktakes WHERE id = @s", ("s", stocktake)));
    }

    protected async Task SellAsync(Guid medicine, int quantity, DateTimeOffset? at = null)
    {
        var context = await Pharmacy.StockContextAsync();
        (await Pharmacy.SellAsync(at is null ? context : context with { At = at.Value }, StockData.Line(medicine, quantity))).Failure.Should().BeNull();
    }

    protected async Task<int> OnHandAsync(Guid batch) => (await Pharmacy.BalanceAsync(batch)).OnHand;

    protected Task<string> AuditAsync(Guid stocktake, string fields) => Pharmacy.ScalarAsync<string>($"SELECT concat_ws(' ', {fields}) FROM platform.audit_logs WHERE entity_id = @s ORDER BY occurred_at DESC, id DESC LIMIT 1", ("s", stocktake));

    protected Task<long> MovementsAsync(Guid stocktake) => Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_movements WHERE source_document_type = 'Stocktake' AND source_document_id = @s", ("s", stocktake));
}

/// <summary>US-04-23: scope, start with a snapshot, cancellation.</summary>
public sealed class StocktakeStartTests(TestPharmacy pharmacy) : StocktakeTest(pharmacy)
{
    [Fact] // US-04-23-AC1, TS-04-160, VR-04-017
    public async Task A_cycle_count_needs_a_scope_and_a_full_count_has_none()
    {
        var (medicine, category) = (await MedicineAsync(), await Pharmacy.CategoryAsync("Antibiotics"));

        var draft = Ok(await Keeper.PostAsync(Stocktakes, new { type = "Cycle", note = " Shelf 3 ", medicineIds = new[] { medicine, medicine }, categoryIds = new[] { category } }), 201);

        (draft["status"].GetString(), draft["number"].ValueKind, draft["lineCount"].GetInt32(), draft["note"].GetString()).Should().Be(("Draft", JsonValueKind.Null, 0, "Shelf 3"));
        draft["medicines"].EnumerateArray().Single().GetProperty("id").GetGuid().Should().Be(medicine);
        draft["categoryIds"].EnumerateArray().Single().GetGuid().Should().Be(category);
        (await Keeper.GetAsync($"{Stocktakes}/{draft.Id}")).Text.Should().Be(draft.Text);
        (await LinesAsync(draft.Id)).Should().BeEmpty();
        foreach (var scope in new object[] { new { type = "Cycle" }, new { type = "Cycle", medicineIds = Array.Empty<Guid>() }, new { type = "Full", medicineIds = new[] { medicine } }, new { type = "Full", categoryIds = new[] { category } } })
        {
            Answer(await Keeper.PostAsync(Stocktakes, scope)).Should().Be((422, "INVENTORY.STOCKTAKE_SCOPE_INVALID"));
        }

        (await Keeper.PostAsync(Stocktakes, new { type = "Some", note = new string('x', 1001), medicineIds = new[] { Guid.NewGuid() } }))["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("type", "note", "medicineIds");
        (await Keeper.PostAsync(Stocktakes, new { type = "Cycle", categoryIds = new[] { Guid.NewGuid() } })).FieldError("categoryIds").Should().Be("COMMON.NOT_FOUND");
        Ok(await Keeper.GetAsync($"{Stocktakes}?status=Draft"))["items"].EnumerateArray().Select(d => d.GetProperty("id").GetGuid()).Should().Contain(draft.Id);
        (await Keeper.GetAsync($"{Stocktakes}?status=Open")).FieldError("status").Should().Be("COMMON.INVALID_ENUM");
    }

    [Fact] // US-04-23-AC2, TS-04-161, FR-04-059: expired and quarantined stock is counted too, empty batches are not
    public async Task The_start_takes_a_snapshot_of_every_batch_with_stock()
    {
        var parent = await Pharmacy.CategoryAsync();
        var inCategory = (await Pharmacy.MedicineAsync(new { categoryId = await Pharmacy.CategoryAsync(parentId: parent), packSize = 20 })).Id;
        var medicine = await MedicineAsync();
        var fresh = await Pharmacy.BatchAsync(medicine, 50);
        await SellAsync(medicine, 4);
        var expired = await Pharmacy.BatchAsync(medicine, 7, Today.AddDays(-3));
        var blocked = await Pharmacy.BatchAsync(inCategory, 9, quarantined: true);
        await Pharmacy.BatchAsync(medicine, 0);
        await Pharmacy.BatchAsync(medicine, 5, branch: Pharmacy.OtherBranchId);
        await Pharmacy.BatchAsync(await MedicineAsync(), 5);
        var draft = Ok(await Keeper.PostAsync(Stocktakes, new { type = "Cycle", medicineIds = new[] { medicine }, categoryIds = new[] { parent } }), 201);
        Answer(await Keeper.PostAsync($"{Stocktakes}/{draft.Id}/start")).Should().Be((428, "COMMON.PRECONDITION_REQUIRED"));
        Answer(await Keeper.PostAsync($"{Stocktakes}/{draft.Id}/start", ifMatch: "\"1\"")).Should().Be((412, "COMMON.CONCURRENCY_CONFLICT"));

        var started = Ok(await StartAsync(draft));

        started["status"].GetString().Should().Be("Counting");
        started["number"].GetString().Should().MatchRegex(@"^CAI01-STK-20\d\d-\d{6}$");
        started["startedAt"].GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
        (started["startedBy"].GetGuid(), started["lineCount"].GetInt32(), started["openCount"].GetInt32()).Should().Be((Keeper.Id, 3, 3));
        await using var s = await Db.OpenAsync();
        (await s.QueryAsync("SELECT batch_id, snapshot_on_hand, snapshot_sequence FROM inventory.stocktake_lines WHERE stocktake_id = @s", r => (r.GetGuid(0), r.GetInt32(1), r.GetInt64(2)), ("s", started.Id)))
            .Should().BeEquivalentTo([(fresh, 46, 2L), (expired, 7, 1L), (blocked, 9, 1L)]);
        (await AuditAsync(started.Id, "action, before_json ->> 'status', after_json ->> 'status', after_json ->> 'number', after_json ->> 'lineCount'")).Should().Be($"INVENTORY.STOCKTAKE_STATUS_CHANGED Draft Counting {started["number"].GetString()} 3");
        Answer(await StartAsync(started)).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"));
    }

    [Fact] // US-04-23-AC3, TS-04-162, BR-04-022
    public async Task A_batch_is_counted_by_one_stocktake_at_a_time()
    {
        var (shared, other) = (await MedicineAsync(), await MedicineAsync());
        var batch = await Pharmacy.BatchAsync(shared, 5);
        await Pharmacy.BatchAsync(other, 5);
        var first = await StartedAsync(shared);
        var second = await DraftAsync(shared, other);

        var refused = await StartAsync(second);

        Answer(refused).Should().Be((409, "INVENTORY.STOCKTAKE_SCOPE_OVERLAP"));
        var overlap = refused["batches"].EnumerateArray().Single();
        (overlap.GetProperty("batchId").GetGuid(), overlap.GetProperty("stocktakeNumber").GetString()).Should().Be((batch, first["number"].GetString()));
        overlap.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["batchId", "medicineId", "batchNumber", "stocktakeNumber"], "no quantity");
        (await Keeper.GetAsync($"{Stocktakes}/{second.Id}"))["status"].GetString().Should().Be("Draft");

        Ok(await CountAsync(first.Id, batch, 5));
        Ok(await SubmitAsync(first.Id));
        (await StartAsync(second)).Code.Should().Be("INVENTORY.STOCKTAKE_SCOPE_OVERLAP", "it waits for approval");
        Ok(await ApproveAsync(first.Id));
        Ok(await StartAsync(second));
    }

    [Fact] // US-04-23-AC3: also when they start at the same moment
    public async Task Of_stocktakes_that_start_together_one_gets_the_batch()
    {
        for (var i = 0; i < 4; i++)
        {
            var medicine = await MedicineAsync();
            await Pharmacy.BatchAsync(medicine, 5);
            var drafts = new[] { await DraftAsync(medicine), await DraftAsync(medicine), await DraftAsync(medicine) };

            var answers = await Task.WhenAll(drafts.Select(d => StartAsync(d)));

            answers.Select(Answer).Order().Should().Equal((200, null), (409, "INVENTORY.STOCKTAKE_SCOPE_OVERLAP"), (409, "INVENTORY.STOCKTAKE_SCOPE_OVERLAP"));
        }
    }

    [Fact] // US-04-23-AC4, TS-04-163
    public async Task Sales_go_on_during_the_count()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 100);
        var stocktake = await StartedAsync(medicine);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => SellAsync(medicine, 1)));

        (await OnHandAsync(batch)).Should().Be(90);
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_movements m JOIN inventory.stocktake_lines l ON l.batch_id = m.batch_id WHERE l.stocktake_id = @s AND m.type = 'Sale' AND m.batch_sequence > l.snapshot_sequence", ("s", stocktake.Id))).Should().Be(10);
    }

    [Fact] // US-04-23-AC2: the snapshot fits the last movement although sales run at the same moment
    public async Task A_start_between_sales_has_a_snapshot_that_fits_its_sequence()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 200);
        var draft = await DraftAsync(medicine);

        var sales = Enumerable.Range(0, 40).Select(_ => SellAsync(medicine, 1)).ToList();
        var stocktake = Ok(await StartAsync(draft));
        await Task.WhenAll(sales);

        (await Pharmacy.ScalarAsync<bool>("SELECT l.snapshot_on_hand = m.balance_after FROM inventory.stocktake_lines l JOIN inventory.stock_movements m ON m.batch_id = l.batch_id AND m.batch_sequence = l.snapshot_sequence WHERE l.stocktake_id = @s", ("s", stocktake.Id))).Should().BeTrue();
        Ok(await CountAsync(stocktake.Id, batch, 160));
        (await LinesAsync(stocktake.Id, Manager))[0].GetProperty("variance").GetInt32().Should().Be(0);
    }

    [Fact] // Error scenario of US-04-23: a balance that is locked too long
    public async Task A_start_that_waits_too_long_can_be_repeated()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 5);
        var (draft, context) = (await DraftAsync(medicine), await Pharmacy.StockContextAsync());

        await Db.TransactAsync(async s =>
        {
            await StockLedger.LockAsync(s, context, [batch]);
            Answer(await StartAsync(draft)).Should().Be((503, "COMMON.LOCK_TIMEOUT"));
            return Result.Success();
        });

        Ok(await StartAsync(draft));
    }

    [Fact] // SPEC-04 §8.3, BR-04-033, FR-04-041
    public async Task A_cancelled_stocktake_changes_nothing_and_frees_its_batches()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 5);
        var stocktake = await StartedAsync(medicine);
        var metadata = $"{Url}/batches/{batch}/metadata";
        async Task<ApiResponse> Correct() => await Manager.PatchAsync(metadata, new { batchNumber = $"N{Guid.NewGuid():N}"[..12], reason = Reason }, (await Manager.GetAsync($"{Url}/batches/{batch}")).ETag);
        Answer(await Correct()).Should().Be((409, "INVENTORY.BATCH_METADATA_LOCKED"), "people look for the label in their list");
        Ok(await CountAsync(stocktake.Id, batch, 1));
        Task<ApiResponse> Cancel(string? reason, string? etag) => Keeper.PostAsync($"{Stocktakes}/{stocktake.Id}/cancel", new { reason }, etag);
        (await Cancel("short", stocktake.ETag)).FieldError("reason").Should().Be("INVENTORY.REASON_REQUIRED");
        Answer(await Cancel(Reason, null)).Should().Be((428, "COMMON.PRECONDITION_REQUIRED"));

        var cancelled = Ok(await Cancel(Reason, stocktake.ETag));

        (cancelled["status"].GetString(), cancelled["cancelReason"].GetString(), cancelled["number"].GetString()).Should().Be(("Cancelled", Reason, stocktake["number"].GetString()));
        (await AuditAsync(stocktake.Id, "before_json ->> 'status', after_json ->> 'status', after_json ->> 'reason'")).Should().Be($"Counting Cancelled {Reason}");
        (await OnHandAsync(batch)).Should().Be(5);
        Answer(await CountAsync(stocktake.Id, batch, 2)).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"));
        Answer(await Cancel(Reason, cancelled.ETag)).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"));
        Ok(await Correct());
        await StartedAsync(medicine);
    }

    [Fact] // US-04-23-AC6, US-04-24-AC7, US-04-25-AC8, TS-04-165, TS-04-172, TS-04-180 (all roles and branches: AuthorizationTests; another organization: OtherOrganizationTests)
    public async Task Only_the_people_of_the_branch_count_and_only_approvers_approve()
    {
        var medicine = await MedicineAsync();
        await Pharmacy.BatchAsync(medicine, 5);
        var stocktake = await StartedAsync(medicine);
        var cashier = await Pharmacy.UserAsync(SystemRoles.Cashier);
        var elsewhere = Stocktakes.Replace(Pharmacy.BranchId.ToString(), Pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal);

        Answer(await cashier.PostAsync(Stocktakes, new { type = "Full" })).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await cashier.GetAsync($"{Stocktakes}/{stocktake.Id}/lines")).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await Keeper.GetAsync($"{elsewhere}/{stocktake.Id}/lines")).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));
        Answer(await Pharmacy.Owner.GetAsync($"{elsewhere}/{stocktake.Id}/lines")).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await Pharmacy.Owner.PostAsync($"{elsewhere}/{stocktake.Id}/submit", ifMatch: stocktake.ETag)).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await ApproveAsync(stocktake.Id, user: Keeper)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await Keeper.PostAsync($"{Stocktakes}/{stocktake.Id}/return-for-recount", new { lineIds = new[] { Guid.NewGuid() }, reason = Reason }, stocktake.ETag)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await Manager.PostAsync($"{elsewhere}/{stocktake.Id}/approve", key: Key())).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));
    }
}

/// <summary>US-04-25 with a custom role: whoever only approves reads what is approved, and writes nothing else.</summary>
public sealed class StocktakeApproverTests(TestPharmacy pharmacy) : StocktakeTest(pharmacy)
{
    private static readonly string[] OnlyApprove = ["inventory.stocktakes.approve"];

    [Fact] // US-04-25-AC8, US-04-24-AC1, US-01-09
    public async Task A_role_that_only_approves_reads_stocktakes_and_changes_no_count()
    {
        var role = Ok(await Pharmacy.Owner.PostAsync("/api/v1/roles", new { nameEn = "Approver", nameAr = "معتمد", permissions = OnlyApprove, maxDiscountPercent = (decimal?)null }), 201);
        var approver = await Pharmacy.UserAsync(SystemRoles.Cashier);
        await Pharmacy.ExecuteAsync("UPDATE identity.user_roles SET role_id = @r WHERE user_id = @u", ("r", role.Id), ("u", approver.Id));
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 50);
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, batch, 44));

        Answer(await CountAsync(stocktake.Id, batch, 45, user: approver)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await AddAsync(stocktake.Id, medicine, "NEW1", 1, user: approver)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await SubmitAsync(stocktake.Id, approver)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await approver.PostAsync(Stocktakes, new { type = "Full" })).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Ok(await SubmitAsync(stocktake.Id));

        Ok(await approver.GetAsync(Stocktakes))["items"].EnumerateArray().Select(s => s.GetProperty("id").GetGuid()).Should().Contain(stocktake.Id);
        Ok(await approver.GetAsync($"{Stocktakes}/{stocktake.Id}"))["totals"].GetProperty("lines").GetInt32().Should().Be(1);
        (await LinesAsync(stocktake.Id, approver)).Single().GetProperty("variance").GetInt32().Should().Be(-6);
        Answer(await approver.GetAsync(Stocktakes.Replace(Pharmacy.BranchId.ToString(), Pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal))).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));
        Ok(await ApproveAsync(stocktake.Id, user: approver));
        (await OnHandAsync(batch)).Should().Be(44);
        (await LinesAsync(stocktake.Id)).Single().TryGetProperty("variance", out _).Should().BeFalse("the counter still does not see it");
    }
}

/// <summary>US-04-24: blind counting, found batches and the submission.</summary>
public sealed class StocktakeCountTests(TestPharmacy pharmacy) : StocktakeTest(pharmacy)
{
    private static readonly string[] Secret = ["batchId", "snapshotOnHand", "expected", "variance", "varianceValue", "unitCost"];

    [Fact] // US-04-24-AC1, TS-04-166, BR-04-024: no answer gives a counter the number of the system
    public async Task A_counter_never_gets_the_quantity_of_the_system()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 7719, number: "BL1");
        var stocktake = await StartedAsync(medicine);

        var answers = new List<ApiResponse> { stocktake, await Keeper.GetAsync($"{Stocktakes}/{stocktake.Id}/lines"), await CountAsync(stocktake.Id, batch, 3), await Keeper.GetAsync($"{Stocktakes}/{stocktake.Id}/lines"), await Keeper.GetAsync(Stocktakes), await SubmitAsync(stocktake.Id), await Keeper.GetAsync($"{Stocktakes}/{stocktake.Id}") };

        answers.Should().OnlyContain(a => a.Status == 200);
        answers.Should().NotContain(a => a.Text.Contains("7719") || a.Text.Contains("7716") || a.Text.Contains("totals"));
        var line = answers[3]["items"][0];
        (line.GetProperty("batchNumber").GetString(), line.GetProperty("expiryDate").GetString(), line.GetProperty("medicine").GetProperty("id").GetGuid(), line.GetProperty("countedQuantity").GetInt32())
            .Should().Be(("BL1", Date(Today.AddDays(365)), medicine, 3));
        line.EnumerateObject().Select(p => p.Name).Should().NotContain(Secret);
        Answer(await Keeper.GetAsync($"{Stocktakes}/{stocktake.Id}/lines?state=Different")).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));

        var seen = (await LinesAsync(stocktake.Id, Manager, "&state=Different")).Single();
        (seen.GetProperty("batchId").GetGuid(), seen.GetProperty("snapshotOnHand").GetInt32(), seen.GetProperty("expected").GetInt32(), seen.GetProperty("variance").GetInt32()).Should().Be((batch, 7719, 7719, -7716));
    }

    [Fact] // US-04-24-AC2, AC3, TS-04-167, TS-04-168, VR-04-018
    public async Task A_count_is_overwritten_and_the_one_before_stays_in_the_audit_log()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 50);
        var stocktake = await StartedAsync(medicine);
        var start = await StartedHoursAgoAsync(stocktake.Id, 3);
        var line = await LineOfAsync(stocktake.Id, batch);
        var at = start.AddMinutes(72);

        var counted = Ok(await CountAsync(stocktake.Id, batch, 47, at));

        (counted["countedQuantity"].GetInt32(), counted["countedAt"].GetDateTimeOffset(), counted["countedBy"].GetGuid()).Should().Be((47, at, Keeper.Id));
        (await Pharmacy.AuditCountAsync("INVENTORY.STOCKTAKE_COUNT_CHANGED", stocktake.Id)).Should().Be(0, "the first count replaces nothing");
        Ok(await CountAsync(stocktake.Id, batch, 0, user: Manager))["countedBy"].GetGuid().Should().Be(Manager.Id);
        (await AuditAsync(stocktake.Id, "action, before_json ->> 'countedQuantity', after_json ->> 'countedQuantity', after_json ->> 'lineId', before_json ->> 'countedBy'")).Should().Be($"INVENTORY.STOCKTAKE_COUNT_CHANGED 47 0 {line} {Keeper.Id}");

        async Task Refused(object body, string field, string code) => (await Keeper.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{line}", body)).FieldError(field).Should().Be(code);
        await Refused(new { countedQuantity = -1 }, "countedQuantity", "INVENTORY.INVALID_QUANTITY");
        await Refused(new { countedQuantity = 1_000_001 }, "countedQuantity", "INVENTORY.INVALID_QUANTITY");
        await Refused(new { }, "countedQuantity", "INVENTORY.INVALID_QUANTITY");
        await Refused(new { countedQuantity = 1, countedAt = start.AddMinutes(-1) }, "countedAt", "INVENTORY.COUNTED_AT_INVALID");
        await Refused(new { countedQuantity = 1, countedAt = DateTimeOffset.UtcNow.AddMinutes(5) }, "countedAt", "INVENTORY.COUNTED_AT_INVALID");
        await Refused(new { excludeReason = "Lazy" }, "excludeReason", "COMMON.INVALID_ENUM");
        await Refused(new { excludeReason = "Other", excludeNote = "short" }, "excludeNote", "INVENTORY.REASON_REQUIRED");
        await Refused(new { excludeReason = "NotAccessible", countedQuantity = 4 }, "countedQuantity", "COMMON.VALUE_INVALID");
        Ok(await CountAsync(stocktake.Id, batch, 5, DateTimeOffset.UtcNow.AddSeconds(30)))["countedAt"].GetDateTimeOffset().Should().BeBefore(DateTimeOffset.UtcNow.AddSeconds(5), "a clock that is ahead does not count future sales");
        Answer(await Keeper.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{Guid.NewGuid()}", new { countedQuantity = 1 })).Should().Be((404, "COMMON.NOT_FOUND"));
    }

    [Fact] // US-04-24 edge cases: several counters, and the same line at the same moment
    public async Task Several_people_count_at_the_same_time()
    {
        var medicine = await MedicineAsync();
        var batches = new List<Guid>();
        for (var i = 0; i < 8; i++)
        {
            batches.Add(await Pharmacy.BatchAsync(medicine, 10, Today.AddDays(100 + i)));
        }

        var (stocktake, second) = (await StartedAsync(medicine), await Pharmacy.UserAsync(SystemRoles.Inventory));

        (await Task.WhenAll(batches.Select((b, i) => CountAsync(stocktake.Id, b, i, user: i % 2 == 0 ? Keeper : second)))).Should().OnlyContain(a => a.Status == 200);
        (await LinesAsync(stocktake.Id)).Select(l => l.GetProperty("countedQuantity").GetInt32()).Should().Equal(Enumerable.Range(0, 8));
        (await Task.WhenAll(Enumerable.Range(20, 5).Select(q => CountAsync(stocktake.Id, batches[0], q)))).Should().OnlyContain(a => a.Status == 200);
        (await Pharmacy.AuditCountAsync("INVENTORY.STOCKTAKE_COUNT_CHANGED", stocktake.Id)).Should().Be(5, "each count that was replaced is in the log");
    }

    [Fact] // US-04-24: a counter finds a line with a barcode, a name or the batch number, and what is still open
    public async Task Lines_are_searched_and_filtered()
    {
        var name = $"Zentel{Guid.NewGuid():N}"[..16];
        var medicine = (await Pharmacy.MedicineAsync(new { tradeNameEn = name, packSize = 20 })).Id;
        var other = await MedicineAsync();
        var (a, b, c) = (await Pharmacy.BatchAsync(medicine, 5, number: "AA1"), await Pharmacy.BatchAsync(medicine, 5, number: "AA1", cost: 3), await Pharmacy.BatchAsync(other, 5, number: "CC1"));
        var stocktake = await StartedAsync(medicine, other);
        Ok(await CountAsync(stocktake.Id, a, 5));
        Ok(await Keeper.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{await LineOfAsync(stocktake.Id, c)}", new { excludeReason = "NotAccessible" }));
        async Task<Guid[]> Find(string query) => [.. (await LinesAsync(stocktake.Id, Manager, query)).Select(l => l.GetProperty("batchId").GetGuid())];

        (await Find($"&search={name}")).Should().BeEquivalentTo([a, b]);
        (await Find("&search=cc")).Should().Equal(c);
        (await Find("&state=Open")).Should().Equal(b);
        (await Find("&state=Counted")).Should().Equal(a);
        (await Find("&state=Excluded")).Should().Equal(c);
        (await Find("&state=Returned")).Should().BeEmpty();
        (await LinesAsync(stocktake.Id)).Count(l => l.GetProperty("sharesLabel").GetBoolean()).Should().Be(2, "nobody can tell these packs apart");
        (await Keeper.GetAsync($"{Stocktakes}/{stocktake.Id}/lines?state=Lost")).FieldError("state").Should().Be("COMMON.INVALID_ENUM");
        (await Keeper.GetAsync($"{Stocktakes}/{stocktake.Id}/lines?pageSize=1&page=2"))["totalCount"].GetInt32().Should().Be(3);
    }

    [Fact] // US-04-24-AC4, TS-04-169, E-14
    public async Task A_batch_that_is_not_in_the_list_is_added()
    {
        var medicine = await MedicineAsync();
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET last_purchase_cost = 4.25 WHERE id = @m", ("m", medicine));
        var counted = await Pharmacy.BatchAsync(medicine, 5, number: "IN1");
        var empty = await Pharmacy.BatchAsync(medicine, 0, number: "EMPTY1");
        var stocktake = await StartedAsync(medicine);

        var unknown = Ok(await AddAsync(stocktake.Id, medicine, " z5 ", 6, new DateOnly(2027, 6, 30)), 201);
        (unknown["batchNumber"].GetString(), unknown["expiryDate"].GetString(), unknown["isFound"].GetBoolean(), unknown["countedQuantity"].GetInt32()).Should().Be(("Z5", "2027-06-30", true, 6));
        unknown.Body.EnumerateObject().Select(p => p.Name).Should().NotContain(Secret);
        var seen = (await LinesAsync(stocktake.Id, Manager, "&search=z5")).Single();
        (seen.TryGetProperty("batchId", out _), seen.GetProperty("unitCost").GetDecimal(), seen.GetProperty("variance").GetInt32(), seen.GetProperty("varianceValue").GetDecimal()).Should().Be((false, 4.25m, 6, 25.50m));

        Ok(await AddAsync(stocktake.Id, medicine, "EMPTY1", 2, Today.AddDays(365)), 201);
        (await Pharmacy.ScalarAsync<string>("SELECT concat_ws(' ', snapshot_on_hand, snapshot_sequence) FROM inventory.stocktake_lines WHERE stocktake_id = @s AND batch_id = @b", ("s", stocktake.Id), ("b", empty))).Should().Be("0 2");

        Answer(await AddAsync(stocktake.Id, medicine, "Z5", 1, new DateOnly(2027, 6, 30))).Should().Be((409, "INVENTORY.STOCKTAKE_LINE_EXISTS"));
        Answer(await AddAsync(stocktake.Id, medicine, "IN1", 1, Today.AddDays(365))).Should().Be((409, "INVENTORY.STOCKTAKE_LINE_EXISTS"));
        Answer(await AddAsync(stocktake.Id, medicine, "IN1", 1, Today.AddDays(300))).Should().Be((422, "INVENTORY.BATCH_EXPIRY_MISMATCH"));
        Answer(await AddAsync(stocktake.Id, medicine, "Z6", 1, cost: 3)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), "only approvers set a cost");
        var invalid = await Keeper.PostAsync($"{Stocktakes}/{stocktake.Id}/lines", new { batchNumber = "a b", expiry = "soon", countedQuantity = -1 });
        invalid["errors"].EnumerateObject().Select(e => e.Name).Should().BeEquivalentTo("medicineId", "batchNumber", "expiryDate", "countedQuantity");
        var (elsewhere, inactive) = (await MedicineAsync(), await MedicineAsync());
        var there = await Pharmacy.BatchAsync(elsewhere, 8, number: "EL1");
        var other = await StartedAsync(elsewhere);
        var overlap = await AddAsync(stocktake.Id, elsewhere, "EL1", 1, Today.AddDays(365));
        (Answer(overlap), overlap["batches"][0].GetProperty("stocktakeNumber").GetString()).Should().Be(((409, "INVENTORY.STOCKTAKE_SCOPE_OVERLAP"), other["number"].GetString()));
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @m", ("m", inactive));
        Answer(await AddAsync(stocktake.Id, inactive, "Q1", 1)).Should().Be((422, "INVENTORY.MEDICINE_INACTIVE"));
        (await Task.WhenAll(Enumerable.Range(0, 5).Select(i => AddAsync(stocktake.Id, medicine, $"P{i}", i)))).Should().OnlyContain(a => a.Status == 201, "people add at the same time");
        (await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => AddAsync(stocktake.Id, medicine, "SAME", 1)))).Select(Answer).Order().Should().Equal((201, null), (409, "INVENTORY.STOCKTAKE_LINE_EXISTS"), (409, "INVENTORY.STOCKTAKE_LINE_EXISTS"));
        (counted, there).Should().NotBe(default);
    }

    [Fact] // US-04-24-AC5, AC6, TS-04-170, TS-04-171 (no event is published: D-13 and ASSUMPTIONS §2, 2026-12-24)
    public async Task Everything_is_counted_or_excluded_before_the_submission()
    {
        var medicine = await MedicineAsync();
        var (a, b, c) = (await Pharmacy.BatchAsync(medicine, 5, Today.AddDays(50), number: "A1"), await Pharmacy.BatchAsync(medicine, 5, Today.AddDays(60), number: "B1"), await Pharmacy.BatchAsync(medicine, 5, Today.AddDays(70), number: "C1"));
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, a, 5));

        var refused = await SubmitAsync(stocktake.Id);

        (Answer(refused), refused["totalCount"].GetInt32()).Should().Be(((422, "INVENTORY.STOCKTAKE_INCOMPLETE"), 2));
        refused["lines"].EnumerateArray().Select(l => l.GetProperty("batchNumber").GetString()).Should().Equal("B1", "C1");
        Ok(await Keeper.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{await LineOfAsync(stocktake.Id, b)}", new { excludeReason = "NotAccessible" }))["excludeReason"].GetString().Should().Be("NotAccessible");
        Ok(await CountAsync(stocktake.Id, c, 4));
        Answer(await Keeper.PostAsync($"{Stocktakes}/{stocktake.Id}/submit")).Should().Be((428, "COMMON.PRECONDITION_REQUIRED"));

        var submitted = Ok(await SubmitAsync(stocktake.Id));

        (submitted["status"].GetString(), submitted["submittedBy"].GetGuid(), submitted["openCount"].GetInt32(), submitted["excludedCount"].GetInt32(), submitted["needsAnotherPerson"].GetBoolean()).Should().Be(("PendingApproval", Keeper.Id, 0, 1, true));
        (await AuditAsync(stocktake.Id, "before_json ->> 'status', after_json ->> 'status', after_json ->> 'excludedCount'")).Should().Be("Counting PendingApproval 1");
        foreach (var late in new[] { await CountAsync(stocktake.Id, a, 4), await AddAsync(stocktake.Id, medicine, "NEW", 1), await SubmitAsync(stocktake.Id) })
        {
            Answer(late).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"));
        }

        var nothing = await StartedAsync(await MedicineAsync());
        (await SubmitAsync(nothing.Id)).FieldError("lines").Should().Be("INVENTORY.DOCUMENT_LINES_INVALID");
    }

    [Fact] // US-04-24-AC6: a count that arrives together with the submission is either in it or refused
    public async Task No_count_slips_in_after_the_submission()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 5);
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, batch, 1));

        var counts = Enumerable.Range(2, 8).Select(q => CountAsync(stocktake.Id, batch, q)).ToList();
        var submitted = Ok(await SubmitAsync(stocktake.Id));
        var answers = await Task.WhenAll(counts);

        answers.Select(Answer).Should().BeSubsetOf([(200, null), (409, "INVENTORY.INVALID_STATE_TRANSITION")]);
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE entity_id = @s AND action = 'INVENTORY.STOCKTAKE_COUNT_CHANGED'", ("s", stocktake.Id))).Should().Be(answers.Count(a => a.Status == 200));
        submitted["status"].GetString().Should().Be("PendingApproval");
    }
}

/// <summary>US-04-25: differences, recount and posting.</summary>
public sealed class StocktakeApprovalTests(TestPharmacy pharmacy) : StocktakeTest(pharmacy)
{
    private static readonly string[] WrittenByApproval = ["platform.idempotency_records", "inventory.batches", "inventory.batch_balances", "inventory.stock_movements", "inventory.stocktake_lines", "inventory.stocktakes", "platform.audit_logs"];

    /// <summary>A stocktake of these medicines, counted and submitted.</summary>
    private async Task<ApiResponse> SubmittedAsync(Guid[] medicines, params (Guid Batch, int Quantity)[] counts)
    {
        var stocktake = await StartedAsync(medicines);
        foreach (var (batch, quantity) in counts)
        {
            Ok(await CountAsync(stocktake.Id, batch, quantity));
        }

        return Ok(await SubmitAsync(stocktake.Id));
    }

    private Task<ApiResponse> ReturnAsync(ApiResponse stocktake, string? reason, params Guid[] lines) => Manager.PostAsync($"{Stocktakes}/{stocktake.Id}/return-for-recount", new { lineIds = lines, reason }, stocktake.ETag);

    [Theory] // US-04-25-AC1, TS-04-173, BR-04-023, E-13: minutes after the start; the first row has the numbers of the criterion
    [InlineData(72, 44, 47, -3)] // 3 were sold before the count and 2 after it
    [InlineData(30, 47, 47, 0)] // a sale at exactly the time of the count was before it
    [InlineData(29, 47, 50, -3)]
    [InlineData(90, 45, 45, 0)]
    [InlineData(100, 50, 45, 5)]
    public async Task The_difference_is_against_the_stock_at_the_time_of_the_count(int countedAt, int counted, int expected, int variance)
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 53, cost: 2.5m);
        await SellAsync(medicine, 3); // in the snapshot already
        var stocktake = await StartedAsync(medicine);
        var start = await StartedHoursAgoAsync(stocktake.Id, 3);
        await SellAsync(medicine, 3, start.AddMinutes(30));
        await SellAsync(medicine, 2, start.AddMinutes(90));
        Ok(await CountAsync(stocktake.Id, batch, counted, start.AddMinutes(countedAt)));

        var line = (await LinesAsync(stocktake.Id, Manager)).Single();

        (line.GetProperty("snapshotOnHand").GetInt32(), line.GetProperty("expected").GetInt32(), line.GetProperty("variance").GetInt32(), line.GetProperty("varianceValue").GetDecimal()).Should().Be((50, expected, variance, variance * 2.5m));
        var totals = (await Manager.GetAsync($"{Stocktakes}/{stocktake.Id}"))["totals"];
        (totals.GetProperty("lines").GetInt32(), totals.GetProperty("surplus").GetDecimal(), totals.GetProperty("shortage").GetDecimal()).Should().Be((variance == 0 ? 0 : 1, Math.Max(variance, 0) * 2.5m, Math.Min(variance, 0) * 2.5m));

        Ok(await SubmitAsync(stocktake.Id));
        Ok(await ApproveAsync(stocktake.Id));
        (await OnHandAsync(batch)).Should().Be(45 + variance);
    }

    [Fact] // US-04-25-AC2, TS-04-174, SPEC-10 §8.3
    public async Task The_approval_posts_the_differences_to_the_stock_of_now()
    {
        var medicine = await MedicineAsync();
        var (a, b, c, d) = (await Pharmacy.BatchAsync(medicine, 48, Today.AddDays(40), 10), await Pharmacy.BatchAsync(medicine, 20, Today.AddDays(50), 10), await Pharmacy.BatchAsync(medicine, 8, Today.AddDays(60), 5), await Pharmacy.BatchAsync(medicine, 30, Today.AddDays(70), 5));
        var stocktake = await StartedAsync(medicine);
        foreach (var (batch, quantity) in new[] { (a, 45), (b, 20), (c, 10) })
        {
            Ok(await CountAsync(stocktake.Id, batch, quantity));
        }

        Ok(await Keeper.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{await LineOfAsync(stocktake.Id, d)}", new { excludeReason = "Other", excludeNote = "The shelf is being repaired" }));
        await SellAsync(medicine, 3); // after the count, from the first batch
        var submitted = Ok(await SubmitAsync(stocktake.Id));
        Answer(await Manager.PostAsync($"{Stocktakes}/{stocktake.Id}/approve")).Should().Be((400, "COMMON.IDEMPOTENCY_KEY_REQUIRED"));
        Answer(await ApproveAsync(stocktake.Id, ifMatch: "\"1\"")).Should().Be((412, "COMMON.CONCURRENCY_CONFLICT"));

        var posted = Ok(await ApproveAsync(stocktake.Id, ifMatch: submitted.ETag));

        (posted["status"].GetString(), posted["approvedBy"].GetGuid(), posted["excludedCount"].GetInt32()).Should().Be(("Posted", Manager.Id, 1));
        (await OnHandAsync(a), await OnHandAsync(b), await OnHandAsync(c), await OnHandAsync(d)).Should().Be((42, 20, 10, 30));
        await using var s = await Db.OpenAsync();
        (await s.QueryAsync("SELECT batch_id, type, quantity_delta, source_document_type FROM inventory.stock_movements WHERE source_document_id = @s", r => (r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetString(3)), ("s", stocktake.Id)))
            .Should().BeEquivalentTo([(a, "StocktakeVariance", -3, "Stocktake"), (c, "StocktakeVariance", 2, "Stocktake")]);
        (await AuditAsync(stocktake.Id, "action, before_json ->> 'status', after_json ->> 'status', after_json ->> 'varianceLines', after_json ->> 'surplus', after_json ->> 'shortage'")).Should().Be("INVENTORY.STOCKTAKE_APPROVED PendingApproval Posted 2 10.00 -30.00");
        (await Pharmacy.Owner.GetAsync($"{Url}/movements?batchId={a}&type=StocktakeVariance"))["items"][0].GetProperty("sourceDocumentNumber").GetString().Should().Be(posted["number"].GetString());
        await SellAsync(medicine, 1);
        (await LinesAsync(stocktake.Id, Manager)).Select(l => l.TryGetProperty("variance", out var v) ? v.GetInt32() : (int?)null).Should().Equal([-3, 0, 2, null], "the result stays as it was approved");
        Answer(await ApproveAsync(stocktake.Id)).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"));
    }

    [Fact] // US-04-25-AC3, AC5, TS-04-175, TS-04-177, E-12
    public async Task A_difference_that_no_longer_fits_is_counted_again()
    {
        var medicine = await MedicineAsync();
        var (first, second) = (await Pharmacy.BatchAsync(medicine, 5, Today.AddDays(40)), await Pharmacy.BatchAsync(medicine, 10, Today.AddDays(90)));
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, first, 0));
        Ok(await CountAsync(stocktake.Id, second, 12));
        await SellAsync(medicine, 2);
        var submitted = Ok(await SubmitAsync(stocktake.Id));

        var refused = await ApproveAsync(stocktake.Id);

        Answer(refused).Should().Be((409, "INVENTORY.STOCKTAKE_VARIANCE_CONFLICT"));
        var line = await LineOfAsync(stocktake.Id, first);
        refused["lines"].EnumerateArray().Single().GetProperty("lineId").GetGuid().Should().Be(line);
        ((await OnHandAsync(first)), (await OnHandAsync(second)), await MovementsAsync(stocktake.Id)).Should().Be((3, 10, 0L), "nothing is posted");

        (await ReturnAsync(submitted, "short", line)).FieldError("reason").Should().Be("INVENTORY.REASON_REQUIRED");
        (await ReturnAsync(submitted, Reason)).FieldError("lineIds").Should().Be("COMMON.REQUIRED");
        (await ReturnAsync(submitted, Reason, line, Guid.NewGuid())).FieldError("lineIds").Should().Be("COMMON.NOT_FOUND");
        var returned = Ok(await ReturnAsync(submitted, Reason, line));

        (returned["status"].GetString(), returned["round"].GetInt32(), returned["recountReason"].GetString(), returned["openCount"].GetInt32(), returned["submittedBy"].ValueKind).Should().Be(("Counting", 2, Reason, 1, JsonValueKind.Null));
        (await AuditAsync(stocktake.Id, "before_json ->> 'status', after_json ->> 'status', before_json -> 'lines' -> 0 ->> 'countedQuantity', after_json ->> 'reason'")).Should().Be($"PendingApproval Counting 0 {Reason}");
        var open = (await LinesAsync(stocktake.Id, query: "&state=Returned")).Single();
        (open.GetProperty("id").GetGuid(), open.GetProperty("isReturned").GetBoolean(), open.GetProperty("isOpen").GetBoolean(), open.GetProperty("countedQuantity").ValueKind).Should().Be((line, true, true, JsonValueKind.Null));
        Answer(await CountAsync(stocktake.Id, second, 11)).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"), "only the returned line is open");
        Answer(await SubmitAsync(stocktake.Id)).Should().Be((422, "INVENTORY.STOCKTAKE_INCOMPLETE"));
        Ok(await CountAsync(stocktake.Id, first, 1));
        Ok(await CountAsync(stocktake.Id, first, 2)); // and corrected before the submission
        Ok(await SubmitAsync(stocktake.Id));
        Ok(await ApproveAsync(stocktake.Id));
        ((await OnHandAsync(first)), (await OnHandAsync(second))).Should().Be((2, 12));
    }

    [Fact] // US-04-25-AC4, TS-04-176, BR-G-28: whoever counted may not approve either
    public async Task Nobody_approves_the_own_count()
    {
        var medicine = await MedicineAsync();
        var (a, b) = (await Pharmacy.BatchAsync(medicine, 5), await Pharmacy.BatchAsync(medicine, 5));
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, a, 4, user: Manager));
        Ok(await CountAsync(stocktake.Id, a, 5)); // replaced by somebody else, and still a part of the count
        Ok(await CountAsync(stocktake.Id, b, 5));
        var submitter = await Pharmacy.UserAsync(SystemRoles.Manager);
        Ok(await SubmitAsync(stocktake.Id, submitter));

        foreach (var user in new[] { submitter, Manager })
        {
            Answer(await ApproveAsync(stocktake.Id, user: user)).Should().Be((403, "INVENTORY.SELF_APPROVAL_NOT_ALLOWED"));
            (await user.GetAsync($"{Stocktakes}/{stocktake.Id}"))["needsAnotherPerson"].GetBoolean().Should().BeTrue();
        }

        (await Pharmacy.Owner.GetAsync($"{Stocktakes}/{stocktake.Id}"))["needsAnotherPerson"].GetBoolean().Should().BeFalse();
        Ok(await ApproveAsync(stocktake.Id, user: Pharmacy.Owner));
        await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync("UPDATE inventory.stocktakes SET approved_by = submitted_by WHERE id = @s", ("s", stocktake.Id))).Should().ThrowAsync<Npgsql.PostgresException>();
    }

    [Fact] // US-04-25-AC5: stock that a return to a supplier holds cannot disappear
    public async Task A_shortage_does_not_take_reserved_stock()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 10, reserved: 6);
        var stocktake = await SubmittedAsync([medicine], (batch, 5));

        Answer(await ApproveAsync(stocktake.Id)).Should().Be((409, "INVENTORY.STOCKTAKE_VARIANCE_CONFLICT"));

        (await Pharmacy.BalanceAsync(batch)).Should().Be((10, 6, 1L, "Active"));
    }

    [Fact] // US-04-25-AC6, TS-04-178, US-04-24-AC4
    public async Task A_found_batch_enters_the_stock_with_the_approval()
    {
        var medicine = await MedicineAsync();
        var known = await Pharmacy.BatchAsync(medicine, 5, number: "IN1", supplier: Supplier);
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, known, 5));
        var line = Ok(await AddAsync(stocktake.Id, medicine, "Z5", 6), 201).Id;
        Ok(await AddAsync(stocktake.Id, medicine, "NONE", 0), 201);
        Ok(await SubmitAsync(stocktake.Id));

        var refused = await ApproveAsync(stocktake.Id);
        (Answer(refused), refused["lines"][0].GetProperty("lineId").GetGuid()).Should().Be(((422, "INVENTORY.STOCKTAKE_COST_MISSING"), line), "nothing was ever paid for this medicine");
        (await Manager.GetAsync($"{Stocktakes}/{stocktake.Id}"))["totals"].GetProperty("withoutCost").GetInt32().Should().Be(1);
        Task<ApiResponse> Cost(decimal? cost, TestUser user) => user.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{line}/unit-cost", new { unitCost = cost });
        Answer(await Cost(3, Keeper)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await Cost(-1, Manager)).FieldError("unitCost").Should().Be("INVENTORY.UNIT_COST_INVALID");
        Ok(await Cost(3.5m, Manager))["varianceValue"].GetDecimal().Should().Be(21);
        (await AuditAsync(stocktake.Id, "action, after_json ->> 'unitCost'")).Should().Be("INVENTORY.STOCKTAKE_COUNT_CHANGED 3.5");
        Answer(await Manager.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{await LineOfAsync(stocktake.Id, known)}/unit-cost", new { unitCost = 1 })).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"), "a known batch has its cost");

        Ok(await ApproveAsync(stocktake.Id));

        (await Pharmacy.ScalarAsync<string>("SELECT concat_ws(' ', b.batch_number, b.unit_cost, b.supplier_id IS NULL, b.status, l.on_hand, m.type, m.quantity_delta) FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id JOIN inventory.stock_movements m ON m.batch_id = b.id WHERE b.medicine_id = @m AND b.id <> @k", ("m", medicine), ("k", known)))
            .Should().Be("Z5 3.5000 t Active 6 StocktakeVariance 6");
        (await LineOfAsync(stocktake.Id, await Pharmacy.ScalarAsync<Guid>("SELECT id FROM inventory.batches WHERE medicine_id = @m AND batch_number = 'Z5'", ("m", medicine)))).Should().Be(line);
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = @m", ("m", medicine))).Should().Be(2, "a count of 0 creates nothing");
    }

    [Fact] // US-04-24-AC4: the literal criterion takes 0 as the snapshot of a batch outside the scope, which would double its stock (ASSUMPTIONS §2)
    public async Task A_known_batch_outside_the_list_is_compared_with_its_own_stock()
    {
        var (medicine, other) = (await MedicineAsync(), await MedicineAsync());
        await Pharmacy.BatchAsync(medicine, 5);
        var outside = await Pharmacy.BatchAsync(other, 10, number: "OUT1");
        await SellAsync(other, 1);
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, await Pharmacy.ScalarAsync<Guid>("SELECT batch_id FROM inventory.stocktake_lines WHERE stocktake_id = @s", ("s", stocktake.Id)), 5));
        Ok(await AddAsync(stocktake.Id, other, "OUT1", 8, Today.AddDays(365)), 201);
        await SellAsync(other, 2);
        Ok(await SubmitAsync(stocktake.Id));

        Ok(await ApproveAsync(stocktake.Id));

        (await OnHandAsync(outside)).Should().Be(6, "9 were expected, 8 were there, and 2 were sold after the count");
    }

    [Fact] // US-04-25-AC6: the delivery with the found packs is entered while the count waits
    public async Task A_found_batch_that_arrived_meanwhile_is_not_added_twice()
    {
        var medicine = await MedicineAsync();
        await Pharmacy.BatchAsync(medicine, 5, number: "IN1");
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, await Pharmacy.ScalarAsync<Guid>("SELECT batch_id FROM inventory.stocktake_lines WHERE stocktake_id = @s", ("s", stocktake.Id)), 5));
        var line = Ok(await AddAsync(stocktake.Id, medicine, "NEW7", 220, Today.AddYears(2)), 201).Id;
        await Pharmacy.ExecuteAsync("UPDATE inventory.stocktake_lines SET unit_cost = 1 WHERE id = @l", ("l", line));
        var submitted = Ok(await SubmitAsync(stocktake.Id));
        var receipt = Ok(await Keeper.PostAsync(Receipts, Receipt(Line(medicine, "NEW7"))), 201);
        var batch = Ok(await Keeper.PostAsync($"{Receipts}/{receipt.Id}/post", key: Key()))["lines"][0].GetProperty("batchId").GetGuid();

        Answer(await ApproveAsync(stocktake.Id)).Should().Be((409, "INVENTORY.STOCKTAKE_VARIANCE_CONFLICT"));
        Ok(await ReturnAsync(submitted, Reason, line));
        Ok(await Keeper.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{line}", new { countedQuantity = 219 }));
        Ok(await SubmitAsync(stocktake.Id));
        Ok(await ApproveAsync(stocktake.Id));

        (await OnHandAsync(batch)).Should().Be(219, "the line now belongs to the received batch");
    }

    [Fact] // US-04-25-AC7, CS-10, CS-11
    public async Task An_approval_happens_completely_and_once()
    {
        var medicine = await MedicineAsync();
        var (a, b) = (await Pharmacy.BatchAsync(medicine, 10), await Pharmacy.BatchAsync(medicine, 10));
        var stocktake = await StartedAsync(medicine);
        Ok(await CountAsync(stocktake.Id, a, 7));
        Ok(await CountAsync(stocktake.Id, b, 12));
        Ok(await AddAsync(stocktake.Id, medicine, "Z9", 4), 201);
        await Pharmacy.ExecuteAsync("UPDATE inventory.stocktake_lines SET unit_cost = 1 WHERE stocktake_id = @s AND batch_id IS NULL", ("s", stocktake.Id));
        Ok(await SubmitAsync(stocktake.Id));
        var key = Key();

        await Pharmacy.AssertNoTraceAsync(WrittenByApproval, async () => Ok(await ApproveAsync(stocktake.Id, key)));
        await Pharmacy.DuringAsync("inventory.stock_movements", Faults.ConnectionLost, async () => (await ApproveAsync(stocktake.Id, key)).Status.Should().Be(500), atCommit: true);

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => ApproveAsync(stocktake.Id, key)));
        answers.Should().OnlyContain(r => r.Status == 200);
        answers.Select(r => r.Text).Distinct().Should().ContainSingle();
        (await OnHandAsync(a), await OnHandAsync(b), await MovementsAsync(stocktake.Id)).Should().Be((7, 12, 3L));
        (await Pharmacy.AuditCountAsync("INVENTORY.STOCKTAKE_APPROVED", stocktake.Id)).Should().Be(1);
    }

    [Fact] // US-04-25-AC2, AC7: approvals, returns and sales at the same moment
    public async Task Sales_and_several_approvers_at_once_keep_the_stock_right()
    {
        var medicine = await MedicineAsync();
        var batches = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            batches.Add(await Pharmacy.BatchAsync(medicine, 100, Today.AddDays(100 + i)));
        }

        var stocktake = await StartedAsync(medicine);
        foreach (var (batch, i) in batches.Select((b, i) => (b, i)))
        {
            Ok(await CountAsync(stocktake.Id, batch, 95 + (2 * i)));
        }

        var submitted = Ok(await SubmitAsync(stocktake.Id));
        var other = await Pharmacy.UserAsync(SystemRoles.Manager);

        var sales = Enumerable.Range(0, 30).Select(_ => SellAsync(medicine, 3)).ToList();
        var line = await LineOfAsync(stocktake.Id, batches[0]);
        var decisions = await Task.WhenAll(ApproveAsync(stocktake.Id), ApproveAsync(stocktake.Id, user: other), ApproveAsync(stocktake.Id, user: Pharmacy.Owner), ReturnAsync(submitted, Reason, line));
        await Task.WhenAll(sales);

        decisions.Count(d => d.Status == 200).Should().Be(1);
        decisions.Where(d => d.Status != 200).Select(d => d.Code).Should().OnlyContain(c => c == "INVENTORY.INVALID_STATE_TRANSITION");
        var isPosted = (await Manager.GetAsync($"{Stocktakes}/{stocktake.Id}"))["status"].GetString() == "Posted";
        (await Pharmacy.ScalarAsync<long>("SELECT sum(on_hand) FROM inventory.batch_balances WHERE medicine_id = @m", ("m", medicine))).Should().Be(600 - 90, "the differences add up to 0");
        (await MovementsAsync(stocktake.Id)).Should().Be(isPosted ? 6 : 0);
    }

    [Fact] // BR-04-023: a quarantine, write-off or void between count and approval is only another movement
    public async Task Other_movements_after_the_count_are_kept()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 20, cost: 1);
        var stocktake = await SubmittedAsync([medicine], (batch, 18));
        Ok(await Manager.PostAsync($"{Url}/batches/{batch}/quarantine", new { reason = "Supplier quality notice" }));
        var draft = Ok(await Keeper.PostAsync($"{Url}/write-offs", new { type = "Damaged", lines = new[] { new { batchId = batch, quantity = 5, note = "Broken during delivery" } } }), 201);
        Ok(await Keeper.PostAsync($"{Url}/write-offs/{draft.Id}/submit", key: Key()));

        Ok(await ApproveAsync(stocktake.Id));

        (await Pharmacy.BalanceAsync(batch)).Should().Be((13, 0, 3L, "Quarantined"));
    }

    [Fact] // BR-03-006: units that were counted with another pack size are not posted
    public async Task A_new_pack_size_needs_a_recount()
    {
        var medicine = await MedicineAsync();
        await Pharmacy.BatchAsync(medicine, 0, number: "E1");
        var stocktake = await StartedAsync(medicine);
        var line = Ok(await AddAsync(stocktake.Id, medicine, "E1", 3, Today.AddDays(365)), 201).Id;
        var submitted = Ok(await SubmitAsync(stocktake.Id));
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET pack_size = 30 WHERE id = @m", ("m", medicine));

        Answer(await ApproveAsync(stocktake.Id)).Should().Be((409, "INVENTORY.PACK_SIZE_CHANGED"));

        Ok(await ReturnAsync(submitted, Reason, line));
        Ok(await Keeper.PutAsync($"{Stocktakes}/{stocktake.Id}/lines/{line}", new { countedQuantity = 3 }));
        Ok(await SubmitAsync(stocktake.Id));
        Ok(await ApproveAsync(stocktake.Id));
    }
}

/// <summary>A full count of a large pharmacy, with its limits of time.</summary>
public sealed class StocktakeVolumeTests(TestPharmacy pharmacy) : StocktakeTest(pharmacy)
{
    private const int Batches = 5000;

    [Fact] // US-04-23-AC5, US-04-25-AC7, TS-04-164, TS-04-179, NFR-04-002: 5,000 lines within 15 s; start within 5 s
    public async Task A_full_count_of_five_thousand_batches()
    {
        var medicines = await Pharmacy.MedicinesAsync(1000);
        await FillAsync(medicines, Batches, 40);
        await FillAsync(medicines, 900, 0);
        // Autovacuum does this in a real database. Without it PostgreSQL thinks the new tables are empty, and the foreign key check of each line reads all batches of the branch.
        await Pharmacy.ExecuteAsync("ANALYZE inventory.batches, inventory.batch_balances, inventory.stock_movements");
        var draft = Ok(await Keeper.PostAsync(Stocktakes, new { type = "Full" }), 201);

        var watch = Stopwatch.StartNew();
        var stocktake = Ok(await StartAsync(draft));
        var started = watch.Elapsed;

        stocktake["lineCount"].GetInt32().Should().Be(Batches, "empty batches are not in the list");
        await Pharmacy.ExecuteAsync("UPDATE inventory.stocktake_lines SET counted_quantity = 39 + 2 * (line_no % 2), counted_at = now(), counted_by = @u, edited_by = ARRAY[@u] WHERE stocktake_id = @s", ("s", stocktake.Id), ("u", Keeper.Id));
        watch.Restart();
        (await LinesAsync(stocktake.Id, Manager, "&page=40&state=Different")).Should().HaveCount(100);
        var read = watch.Elapsed;
        Ok(await SubmitAsync(stocktake.Id));
        var key = Key();

        await Pharmacy.DuringAsync("inventory.stock_movements", "IF nextval('public.test_fault_count') > 4000 THEN RAISE EXCEPTION 'injected fault'; END IF", async () => (await ApproveAsync(stocktake.Id, key)).Status.Should().Be(500));
        (await MovementsAsync(stocktake.Id)).Should().Be(0);
        (await Manager.GetAsync($"{Stocktakes}/{stocktake.Id}"))["status"].GetString().Should().Be("PendingApproval");
        watch.Restart();
        var posted = Ok(await ApproveAsync(stocktake.Id, key));
        var approved = watch.Elapsed;

        (await ApproveAsync(stocktake.Id, key)).Text.Should().Be(posted.Text);
        (await MovementsAsync(stocktake.Id)).Should().Be(Batches);
        (await Pharmacy.ScalarAsync<long>("SELECT sum(on_hand) FROM inventory.batch_balances")).Should().Be(Batches * 40L);
        var measured = $"start {started.TotalSeconds:0.0} s, one page {read.TotalSeconds:0.0} s, approval {approved.TotalSeconds:0.0} s";
        started.Should().BeLessThan(TimeSpan.FromSeconds(5), measured);
        read.Should().BeLessThan(TimeSpan.FromSeconds(3), measured);
        approved.Should().BeLessThan(TimeSpan.FromSeconds(15), measured);
    }

    private Task FillAsync(IReadOnlyList<Guid> medicines, int count, int onHand) => Pharmacy.ExecuteAsync("""
        WITH n AS (SELECT gen_random_uuid() AS id, (@medicines)[1 + i % cardinality(@medicines)] AS medicine, i FROM generate_series(1, @count) AS i),
        b AS (INSERT INTO inventory.batches (id, organization_id, branch_id, medicine_id, batch_number, expiry_date, unit_cost, status, created_at, created_by)
            SELECT id, @o, @b, medicine, 'V' || @onHand || '-' || i, @expiry, 2, CASE WHEN @onHand > 0 THEN 'Active' ELSE 'Depleted' END, now(), @u FROM n RETURNING id, medicine_id),
        l AS (INSERT INTO inventory.batch_balances (batch_id, organization_id, branch_id, medicine_id, on_hand, last_movement_sequence, updated_at) SELECT id, @o, @b, medicine_id, @onHand, CASE WHEN @onHand > 0 THEN 1 ELSE 2 END, now() FROM b)
        INSERT INTO inventory.stock_movements (id, organization_id, branch_id, medicine_id, batch_id, batch_sequence, type, quantity_delta, balance_after, unit_cost, source_document_type, source_document_id, occurred_at, business_date, user_id, correlation_id)
        SELECT gen_random_uuid(), @o, @b, b.medicine_id, b.id, v.n, 'OpeningBalance', v.delta, v.balance, 2, 'OpeningBalance', gen_random_uuid(), now(), @today, @u, 'test'
        FROM b, (VALUES (1, greatest(@onHand, 1), greatest(@onHand, 1)), (2, -1, 0)) AS v (n, delta, balance) WHERE v.n = 1 OR @onHand = 0 ORDER BY v.n;
        """, ("medicines", medicines.ToArray()), ("count", count), ("onHand", onHand), ("o", Pharmacy.OrganizationId), ("b", Pharmacy.BranchId), ("u", Pharmacy.OwnerId), ("expiry", Today.AddDays(400)), ("today", Today));
}
