using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-11, US-04-12, US-04-13: adjustments and write-offs with approval by a second person.</summary>
public sealed class InventoryCorrectionTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private static readonly string[] WrittenByPosting =
        ["platform.idempotency_records", "inventory.stock_movements", "inventory.batch_balances", "org.document_sequences", "inventory.stock_documents", "platform.audit_logs"];

    private string Adjustments => Url + "/adjustments";

    private string WriteOffs => Url + "/write-offs";

    private static string Key() => Guid.NewGuid().ToString();

    private async Task<Guid> MedicineAsync(object? overrides = null) => (await Pharmacy.MedicineAsync(overrides)).Id;

    private static object Correct(Guid batch, int quantity, string direction = "Decrease", string reason = "TheftOrLoss", string? note = null)
        => new { batchId = batch, direction, quantity, reasonCode = reason, note };

    private static object Damaged(Guid batch, int quantity) => new { batchId = batch, quantity, note = "Broken during delivery" };

    private async Task<ApiResponse> DraftAsync(string path, object body, TestUser? user = null)
    {
        var draft = await (user ?? Pharmacy.Owner).PostAsync(path, body);
        draft.Status.Should().Be(201, draft.Text);
        return draft;
    }

    private Task<ApiResponse> AdjustAsync(params object[] lines) => DraftAsync(Adjustments, new { lines });

    private async Task<ApiResponse> SubmitAsync(string path, Guid id, string? key = null, TestUser? user = null) => await (user ?? Pharmacy.Owner).PostAsync($"{path}/{id}/submit", key: key ?? Key());

    private static (int Status, string? Code) Answer(ApiResponse response) => (response.Status, response.Code);

    [Fact] // US-04-11-AC1, TS-04-075
    public async Task A_small_adjustment_is_posted_at_once()
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 50);
        var draft = await AdjustAsync(Correct(batch, 4));

        var posted = await SubmitAsync(Adjustments, draft.Id);

        posted.Status.Should().Be(200, posted.Text);
        (posted["status"].GetString(), posted["value"].GetDecimal()).Should().Be(("Posted", 50m));
        posted["number"].GetString().Should().MatchRegex(@"^CAI01-ADJ-20\d\d-\d{6}$");
        (await Pharmacy.BalanceAsync(batch)).Should().Be((46, 0, 2L, "Active"));
        (await Pharmacy.ScalarAsync<string>("SELECT type || ' ' || quantity_delta FROM inventory.stock_movements WHERE source_document_id = @d", ("d", draft.Id))).Should().Be("AdjustmentDecrease -4");
        (await Pharmacy.AuditCountAsync("INVENTORY.ADJUSTMENT_POSTED", draft.Id)).Should().Be(1);
        (await SubmitAsync(Adjustments, draft.Id)).Code.Should().Be("INVENTORY.INVALID_STATE_TRANSITION");
        (await Pharmacy.Owner.GetAsync($"{Url}/movements?batchId={batch}&type=AdjustmentDecrease"))["items"][0].GetProperty("sourceDocumentNumber").GetString().Should().Be(posted["number"].GetString());
    }

    [Theory] // US-04-11-AC2, AC3, TS-04-076, TS-04-077, E-17
    [InlineData("1000.00", "OTC", "Posted")]
    [InlineData("1000.01", "OTC", "PendingApproval")]
    [InlineData("10.00", "Controlled", "PendingApproval")]
    public async Task The_value_and_controlled_medicines_decide_about_the_approval(string value, string prescriptionClass, string status)
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(new { prescriptionClass }), 5, cost: decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
        var draft = await AdjustAsync(Correct(batch, 1));

        var submitted = await SubmitAsync(Adjustments, draft.Id);

        submitted["status"].GetString().Should().Be(status);
        submitted["number"].GetString().Should().NotBeNull();
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(status == "Posted" ? 4 : 5);
        (await Pharmacy.AuditCountAsync("INVENTORY.ADJUSTMENT_SUBMITTED", draft.Id)).Should().Be(status == "Posted" ? 0 : 1);
    }

    [Theory] // US-04-11-AC4, US-04-13-AC6, TS-04-078, TS-04-094, BR-04-015
    [InlineData("StockAdjustment", "1")]
    [InlineData("StockAdjustment", "5000")]
    [InlineData("WriteOff", "1")]
    public async Task More_than_the_available_stock_is_refused_and_the_draft_stays(string type, string cost)
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 10, cost: decimal.Parse(cost, System.Globalization.CultureInfo.InvariantCulture), reserved: 8);
        var path = type == "WriteOff" ? WriteOffs : Adjustments;
        var draft = type == "WriteOff" ? await DraftAsync(path, new { type = "Damaged", lines = new[] { Damaged(batch, 3) } }) : await AdjustAsync(Correct(batch, 3));

        var refused = await SubmitAsync(path, draft.Id);

        Answer(refused).Should().Be((409, "INVENTORY.INSUFFICIENT_STOCK"));
        refused["shortages"][0].GetProperty("sellable").GetInt32().Should().Be(2);
        (await Pharmacy.Owner.GetAsync($"{path}/{draft.Id}")).ETag.Should().Be(draft.ETag);
    }

    [Fact] // US-04-11-AC5, TS-04-079, VR-04-009, VR-04-012
    public async Task Every_wrong_line_is_reported()
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 10);
        var refused = await Pharmacy.Owner.PostAsync(Adjustments, new
        {
            lines = new object[]
            {
                Correct(batch, 1, reason: "Other", note: "fix"), Correct(Guid.NewGuid(), 0, "Up", "Gift"), Correct(batch, 1),
                new { quantity = 1, reasonCode = "FoundStock" }, new { quantity = 1, reasonCode = "FoundStock", newBatch = new { medicineId = Guid.NewGuid(), batchNumber = "F9", expiry = "10/2031", unitCost = 6 } },
            },
        });

        refused["errors"].EnumerateObject().Select(e => (e.Name, e.Value[0].GetString())).Should().Contain(("lines[2].batchId", "INVENTORY.DOCUMENT_LINES_INVALID"));
        refused = await Pharmacy.Owner.PostAsync(Adjustments, new
        {
            lines = new object[]
            {
                Correct(batch, 1, reason: "Other", note: "fix"), Correct(Guid.NewGuid(), 0, "Up", "Gift"),
                new { quantity = 1, reasonCode = "FoundStock" }, new { quantity = 1, reasonCode = "FoundStock", newBatch = new { medicineId = Guid.NewGuid(), batchNumber = "F9", expiry = "10/2031", unitCost = 6 } },
            },
        });
        refused["errors"].EnumerateObject().Select(e => (e.Name, e.Value[0].GetString())).Should().BeEquivalentTo(new[]
        {
            ("lines[0].note", "INVENTORY.REASON_REQUIRED"), ("lines[1].batchId", "COMMON.NOT_FOUND"), ("lines[1].direction", "COMMON.INVALID_ENUM"), ("lines[1].quantity", "INVENTORY.INVALID_QUANTITY"),
            ("lines[1].reasonCode", "COMMON.INVALID_ENUM"), ("lines[2].batchId", "COMMON.REQUIRED"), ("lines[3].newBatch.medicineId", "COMMON.NOT_FOUND"),
        });
        (await Pharmacy.Owner.PostAsync(Adjustments, new { })).FieldError("lines").Should().Be("INVENTORY.DOCUMENT_LINES_INVALID");
    }

    [Fact] // US-04-11-AC6, TS-04-080, BR-04-031, E-20
    public async Task Found_stock_creates_or_increases_a_batch()
    {
        var medicine = await MedicineAsync();
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET last_purchase_cost = 7.25 WHERE id = @m", ("m", medicine));
        object Found(decimal? cost) => new { quantity = 12, reasonCode = "FoundStock", newBatch = new { medicineId = medicine, batchNumber = "f9", expiry = "10/2031", unitCost = cost } };

        await SubmitAsync(Adjustments, (await AdjustAsync(Found(null))).Id);
        await SubmitAsync(Adjustments, (await AdjustAsync(Found(7.25m), Found(8))).Id);

        (await Pharmacy.Owner.GetAsync($"{Url}/batches?medicineId={medicine}"))["items"].EnumerateArray()
            .Select(b => (b.GetProperty("batchNumber").GetString(), b.GetProperty("unitCost").GetDecimal(), b.GetProperty("onHand").GetInt32())).Should().Equal(("F9", 7.25m, 24), ("F9", 8m, 12));

        var draft = await AdjustAsync(Found(9));
        await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @m", ("m", medicine));
        (await SubmitAsync(Adjustments, draft.Id)).Code.Should().Be("INVENTORY.MEDICINE_INACTIVE");
        var known = await Pharmacy.ScalarAsync<Guid>("SELECT id FROM inventory.batches WHERE medicine_id = @m AND unit_cost = 8", ("m", medicine));
        (await SubmitAsync(Adjustments, (await AdjustAsync(Correct(known, 1, "Increase", "CountCorrection"))).Id)).Status.Should().Be(200, "known stock can still be corrected");
    }

    [Fact] // US-04-11-AC7, TS-04-081, FR-04-038
    public async Task A_reclassification_moves_the_stock_to_the_right_batch()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var wrong = await Pharmacy.BatchAsync(await MedicineAsync(), 30, today.AddDays(40), 3, "X1", price: 95);
        object Move(object newBatch) => new { batchId = wrong, quantity = 30, reasonCode = "Reclassification", newBatch };

        (await Pharmacy.Owner.PostAsync(Adjustments, new { lines = new[] { Move(new { batchNumber = "x1" }) } })).FieldError("lines[0].newBatch").Should().Be("INVENTORY.RECLASSIFICATION_INVALID");
        var draft = await AdjustAsync(Move(new { expiry = "07/2031" }));
        var posted = await SubmitAsync(Adjustments, draft.Id);

        (posted.Status, posted["value"].GetDecimal()).Should().Be((200, 180m), "it goes out of one batch and into another");
        (await Pharmacy.BalanceAsync(wrong)).Should().Be((0, 0, 2L, "Depleted"));
        (await Pharmacy.ScalarAsync<string>("""
            SELECT b.batch_number || ' ' || b.expiry_date || ' ' || b.unit_cost || ' ' || b.selling_price_override || ' ' || l.on_hand FROM inventory.stock_movements m
            JOIN inventory.batches b ON b.id = m.batch_id JOIN inventory.batch_balances l ON l.batch_id = b.id WHERE m.source_document_id = @d AND m.type = 'AdjustmentIncrease'
            """, ("d", draft.Id))).Should().Be("X1 2031-07-31 3.0000 95.0000 30");
    }

    [Fact] // US-04-12-AC1, AC2, AC5, TS-04-083, TS-04-084, TS-04-087, BR-G-28
    public async Task Another_person_approves_and_only_one_approval_counts()
    {
        var (keeper, manager, second) = (await Pharmacy.UserAsync("INVENTORY"), await Pharmacy.UserAsync("MANAGER"), await Pharmacy.UserAsync("MANAGER"));
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 100, cost: 480);
        var draft = await DraftAsync(Adjustments, new { lines = new[] { Correct(batch, 5) } }, keeper);
        await SubmitAsync(Adjustments, draft.Id, user: manager); // submitted by another person than the one who entered it
        (await keeper.PostAsync($"{Adjustments}/{draft.Id}/approve", key: Key())).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        Answer(await manager.PostAsync($"{Adjustments}/{draft.Id}/approve", key: Key())).Should().Be((403, "INVENTORY.SELF_APPROVAL_NOT_ALLOWED"));

        var answers = await Task.WhenAll(new[] { second, Pharmacy.Owner }.Select(u => u.PostAsync($"{Adjustments}/{draft.Id}/approve", key: Key())));

        answers.Select(a => a.Status).Should().BeEquivalentTo([200, 409]);
        answers.Single(a => a.Status == 409).Code.Should().Be("INVENTORY.INVALID_STATE_TRANSITION");
        answers.Single(a => a.Status == 200)["approvedBy"].GetGuid().Should().NotBe(manager.Id);
        (await Pharmacy.BalanceAsync(batch)).Should().Be((95, 0, 2L, "Active"));
        (await Pharmacy.AuditCountAsync("INVENTORY.ADJUSTMENT_APPROVED", draft.Id)).Should().Be(1);
    }

    [Fact] // US-04-12-AC3, TS-04-085
    public async Task A_rejection_needs_a_reason_and_moves_nothing()
    {
        var manager = await Pharmacy.UserAsync("MANAGER");
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 100, cost: 480);
        var draft = await AdjustAsync(Correct(batch, 5));
        var submitted = await SubmitAsync(Adjustments, draft.Id);
        Task<ApiResponse> Reject(string reason, string? etag) => manager.PostAsync($"{Adjustments}/{draft.Id}/reject", new { reason }, etag);

        (await Reject("too short", submitted.ETag)).FieldError("reason").Should().Be("INVENTORY.REASON_REQUIRED");
        (await Reject("Count shows no loss", null)).Status.Should().Be(428);
        (await Reject("Count shows no loss", draft.ETag)).Status.Should().Be(412);
        (await Pharmacy.Owner.PostAsync($"{Adjustments}/{draft.Id}/reject", new { reason = "Count shows no loss" }, submitted.ETag)).Code.Should().Be("INVENTORY.SELF_APPROVAL_NOT_ALLOWED");
        var rejected = await Reject("Count shows no loss", submitted.ETag);

        (rejected["status"].GetString(), rejected["number"].GetString(), rejected["rejectionReason"].GetString()).Should().Be(("Rejected", submitted["number"].GetString(), "Count shows no loss"));
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(100);
        (await manager.PostAsync($"{Adjustments}/{draft.Id}/approve", key: Key())).Code.Should().Be("INVENTORY.INVALID_STATE_TRANSITION");
        (await Pharmacy.AuditCountAsync("INVENTORY.ADJUSTMENT_REJECTED", draft.Id)).Should().Be(1);
    }

    [Fact] // US-10-02-AC3: a write-off has an event of its own
    public async Task A_rejected_write_off_moves_nothing_and_is_audited()
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 100, cost: 480);
        var submitted = await SubmitAsync(WriteOffs, (await DraftAsync(WriteOffs, new { type = "Damaged", lines = new[] { Damaged(batch, 5) } })).Id);
        submitted["status"].GetString().Should().Be("PendingApproval");

        var rejected = await (await Pharmacy.UserAsync("MANAGER")).PostAsync($"{WriteOffs}/{submitted.Id}/reject", new { reason = "Count shows no loss" }, submitted.ETag);

        rejected["status"].GetString().Should().Be("Rejected");
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(100);
        (await Pharmacy.AuditCountAsync("INVENTORY.WRITE_OFF_REJECTED", submitted.Id)).Should().Be(1);
    }

    [Fact] // US-04-12-AC4, TS-04-086
    public async Task An_approval_uses_the_stock_of_its_moment()
    {
        var medicine = await MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine, 6, cost: 480);
        var draft = await AdjustAsync(Correct(batch, 5));
        await SubmitAsync(Adjustments, draft.Id);
        await Pharmacy.SellAsync(await Pharmacy.StockContextAsync(), StockData.Line(medicine, 3));

        Answer(await (await Pharmacy.UserAsync("MANAGER")).PostAsync($"{Adjustments}/{draft.Id}/approve", key: Key())).Should().Be((409, "INVENTORY.INSUFFICIENT_STOCK"));
        (await Pharmacy.Owner.GetAsync($"{Adjustments}/{draft.Id}"))["status"].GetString().Should().Be("PendingApproval");
    }

    [Fact] // US-04-13-AC1, AC5, TS-04-089, TS-04-093
    public async Task Damaged_stock_is_written_off_also_from_a_quarantined_batch()
    {
        var medicine = await MedicineAsync();
        var (batch, quarantined) = (await Pharmacy.BatchAsync(medicine, 30, cost: 8), await Pharmacy.BatchAsync(medicine, 12, cost: 1, quarantined: true));
        (await Pharmacy.Owner.PostAsync(WriteOffs, new { type = "Damaged", lines = new[] { new { batchId = batch, quantity = 1 } } })).FieldError("lines[0].note").Should().Be("INVENTORY.REASON_REQUIRED");

        var posted = await SubmitAsync(WriteOffs, (await DraftAsync(WriteOffs, new { type = "Damaged", lines = new[] { Damaged(batch, 5), Damaged(quarantined, 12) } })).Id);

        (posted["status"].GetString(), posted["value"].GetDecimal()).Should().Be(("Posted", 52m));
        posted["number"].GetString().Should().Contain("-WOF-");
        (await Pharmacy.BalanceAsync(batch)).Should().Be((25, 0, 2L, "Active"));
        (await Pharmacy.BalanceAsync(quarantined)).Should().Be((0, 0, 2L, "Quarantined"));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_movements WHERE source_document_id = @d AND type = 'WriteOffDamaged' AND source_document_type = 'WriteOff'", ("d", posted.Id))).Should().Be(2);
        (await Pharmacy.AuditCountAsync("INVENTORY.WRITE_OFF_POSTED", posted.Id)).Should().Be(1);
    }

    [Fact] // US-04-13-AC2, AC3, AC4, TS-04-090 … TS-04-092
    public async Task Expired_stock_is_collected_in_a_draft_and_written_off_after_approval()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await MedicineAsync();
        var fresh = await Pharmacy.BatchAsync(medicine, 5, today.AddDays(1));
        Answer(await Pharmacy.Owner.PostAsync(WriteOffs, new { type = "Expired", lines = new[] { new { batchId = fresh, quantity = 1 } } })).Should().Be((422, "INVENTORY.WRITE_OFF_NOT_EXPIRED"));
        (await Pharmacy.Owner.PostAsync($"{WriteOffs}/expired-prefill")).Code.Should().Be("INVENTORY.NO_EXPIRED_STOCK");

        var older = await Pharmacy.BatchAsync(medicine, 10, today.AddDays(-9), 200, reserved: 4);
        await Pharmacy.BatchAsync(medicine, 7, today.AddDays(-5), reserved: 7);
        var expired = await Pharmacy.BatchAsync(medicine, 9, today, 200);
        var draft = await Pharmacy.Owner.PostAsync($"{WriteOffs}/expired-prefill");
        (await Pharmacy.Owner.GetAsync($"{WriteOffs}/{draft.Id}"))["lines"].EnumerateArray().Select(l => (l.GetProperty("batchId").GetGuid(), l.GetProperty("quantity").GetInt32())).Should().Equal((older, 6), (expired, 9));

        (await SubmitAsync(WriteOffs, draft.Id))["status"].GetString().Should().Be("PendingApproval");
        var approved = await (await Pharmacy.UserAsync("MANAGER")).PostAsync($"{WriteOffs}/{draft.Id}/approve", key: Key());
        approved["status"].GetString().Should().Be("Posted", approved.Text);
        (await Pharmacy.BalanceAsync(expired)).Should().Be((0, 0, 2L, "Expired"));
        (await Pharmacy.AuditCountAsync("INVENTORY.WRITE_OFF_SUBMITTED", draft.Id)).Should().Be(1);
        (await Pharmacy.AuditCountAsync("INVENTORY.WRITE_OFF_APPROVED", draft.Id)).Should().Be(1);
    }

    [Fact] // US-04-13 edge case: the type of a draft can change; a document is found only under its own kind
    public async Task A_draft_can_be_changed_but_not_mistaken_for_another_kind()
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 5, (await Pharmacy.StockContextAsync()).BusinessDate, 1);
        var draft = await DraftAsync(WriteOffs, new { type = "Damaged", lines = new[] { Damaged(batch, 2) } });

        var changed = await Pharmacy.Owner.PutAsync($"{WriteOffs}/{draft.Id}", new { type = "Expired", lines = new[] { new { batchId = batch, quantity = 5 } } }, draft.ETag);
        (changed.Status, changed["writeOffType"].GetString()).Should().Be((200, "Expired"));
        foreach (var response in new[] { await Pharmacy.Owner.GetAsync($"{Adjustments}/{draft.Id}"), await SubmitAsync(Adjustments, draft.Id), await SubmitAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/inventory/write-offs", draft.Id) })
        {
            Answer(response).Should().Be((404, "COMMON.NOT_FOUND"));
        }

        await SubmitAsync(WriteOffs, draft.Id);
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(0);
    }

    [Theory] // US-04-06-AC1, AC2, AC3, TS-04-039 … TS-04-042 (CS-10, CS-11)
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_posting_happens_completely_and_once(bool approval)
    {
        var medicine = await MedicineAsync();
        Guid[] batches = [await Pharmacy.BatchAsync(medicine, 5, cost: approval ? 900 : 1), await Pharmacy.BatchAsync(medicine, 5, cost: 1), await Pharmacy.BatchAsync(medicine, 5, cost: 1)];
        var draft = await AdjustAsync([.. batches.Select(b => Correct(b, 2))]);
        var (user, action, key) = (Pharmacy.Owner, "submit", Key());
        if (approval)
        {
            (await SubmitAsync(Adjustments, draft.Id))["status"].GetString().Should().Be("PendingApproval");
            (user, action) = (await Pharmacy.UserAsync("MANAGER"), "approve");
        }

        Task<ApiResponse> Post() => user.PostAsync($"{Adjustments}/{draft.Id}/{action}", key: key);
        await Pharmacy.AssertNoTraceAsync([.. WrittenByPosting.Where(t => !approval || t != "org.document_sequences")], async () => (await Post()).Status.Should().Be(200));
        await Pharmacy.DuringAsync("inventory.stock_movements", Faults.ConnectionLost, async () => (await Post()).Status.Should().Be(500), atCommit: true);

        var posted = await Post();
        posted.Status.Should().Be(200, posted.Text);
        (await Post()).Text.Should().Be(posted.Text);
        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(3);
        var other = await AdjustAsync(Correct(batches[0], 1));
        (await user.PostAsync($"{Adjustments}/{other.Id}/submit", key: key)).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REUSED");
    }

    [Fact] // US-04-06-AC7, AC8, AC9, TS-04-045 … TS-04-047
    public async Task Busy_data_answers_503_and_refused_users_leave_no_record()
    {
        var context = await Pharmacy.StockContextAsync();
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 5);
        var draft = await AdjustAsync(Correct(batch, 1));
        var key = Key();

        await Db.TransactAsync(async s =>
        {
            await StockLedger.LockAsync(s, context, [batch]);
            Answer(await SubmitAsync(Adjustments, draft.Id, key)).Should().Be((503, "COMMON.LOCK_TIMEOUT"));
            return Result.Success();
        });
        await Pharmacy.DuringAsync("inventory.stock_movements", Faults.Deadlock(3), async () => Answer(await SubmitAsync(Adjustments, draft.Id, key)).Should().Be((503, "COMMON.TRANSIENT_CONFLICT")));

        var cashier = await Pharmacy.UserAsync("CASHIER");
        (await SubmitAsync(Adjustments, draft.Id, user: cashier)).Status.Should().Be(403);
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.idempotency_records WHERE user_id = @u", ("u", cashier.Id))).Should().Be(0);
        (await SubmitAsync(Adjustments, draft.Id, key))["status"].GetString().Should().Be("Posted");
        (await Pharmacy.Owner.PostAsync($"{Adjustments}/{draft.Id}/submit")).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
    }

    [Theory] // BR-04-033
    [InlineData("adjustments")]
    [InlineData("write-offs")]
    [InlineData("opening-balances")]
    public async Task A_draft_is_discarded_with_its_lines_and_audited(string kind)
    {
        var (path, body) = await DocumentAsync(kind);
        var draft = await DraftAsync(path, body);
        var url = $"{path}/{draft.Id}";
        var (cashier, manager) = (await Pharmacy.UserAsync("CASHIER"), await Pharmacy.UserAsync("MANAGER"));

        Answer(await cashier.DeleteAsync(url, draft.ETag)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await manager.DeleteAsync(url.Replace(Pharmacy.BranchId.ToString(), Pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal), draft.ETag)).Should().Be((403, "IDENTITY.BRANCH_ACCESS_DENIED"));
        Answer(await Pharmacy.Owner.DeleteAsync(url.Replace(Pharmacy.BranchId.ToString(), Pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal), draft.ETag)).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await Pharmacy.Owner.DeleteAsync(url)).Should().Be((428, "COMMON.PRECONDITION_REQUIRED"));
        var edited = await Pharmacy.Owner.PutAsync(url, body, draft.ETag);
        Answer(await Pharmacy.Owner.DeleteAsync(url, draft.ETag)).Should().Be((412, "COMMON.CONCURRENCY_CONFLICT"));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_document_lines WHERE document_id = @d", ("d", draft.Id))).Should().Be(1);

        (await Pharmacy.Owner.DeleteAsync(url, edited.ETag)).Status.Should().Be(204);

        (await Pharmacy.ScalarAsync<long>("SELECT (SELECT count(*) FROM inventory.stock_document_lines WHERE document_id = @d) + (SELECT count(*) FROM inventory.stock_documents WHERE id = @d)", ("d", draft.Id))).Should().Be(0);
        (await Pharmacy.AuditCountAsync("INVENTORY.DOCUMENT_DRAFT_DISCARDED", draft.Id)).Should().Be(1);
        Answer(await Pharmacy.Owner.DeleteAsync(url, edited.ETag)).Should().Be((404, "COMMON.NOT_FOUND"));
        Answer(await Pharmacy.Owner.PostAsync($"{url}/{(kind == "opening-balances" ? "post" : "submit")}", key: Key())).Should().Be((404, "COMMON.NOT_FOUND"));
    }

    [Fact] // BR-04-033: after the draft the document only changes its status
    public async Task Only_a_draft_is_discarded()
    {
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 10, cost: 2000);
        var manager = await Pharmacy.UserAsync("MANAGER");
        var (small, pending, rejected) = (await AdjustAsync(Correct(await Pharmacy.BatchAsync(await MedicineAsync(), 10), 1)), await AdjustAsync(Correct(batch, 1)), await AdjustAsync(Correct(batch, 2)));
        await SubmitAsync(Adjustments, small.Id);
        await SubmitAsync(Adjustments, pending.Id);
        var waiting = await SubmitAsync(Adjustments, rejected.Id);
        (await manager.SendAsync(HttpMethod.Post, $"{Adjustments}/{rejected.Id}/reject", new { reason = "Recount the shelf first" }, waiting.ETag)).Status.Should().Be(200);

        foreach (var (id, status) in new[] { (small.Id, "Posted"), (pending.Id, "PendingApproval"), (rejected.Id, "Rejected") })
        {
            var current = await Pharmacy.Owner.GetAsync($"{Adjustments}/{id}");
            current["status"].GetString().Should().Be(status);
            Answer(await Pharmacy.Owner.DeleteAsync($"{Adjustments}/{id}", current.ETag)).Should().Be((409, "INVENTORY.INVALID_STATE_TRANSITION"));
            (await Pharmacy.Owner.GetAsync($"{Adjustments}/{id}")).Text.Should().Be(current.Text);
        }
    }

    [Theory] // BR-04-033: the stock of a discarded draft never enters or leaves the books
    [InlineData("adjustments")]
    [InlineData("opening-balances")]
    public async Task Of_a_discard_and_a_posting_at_the_same_moment_one_succeeds(string kind)
    {
        for (var round = 0; round < 10; round++)
        {
            var (path, body) = await DocumentAsync(kind);
            var draft = await DraftAsync(path, body);

            var answers = await Task.WhenAll(Pharmacy.Owner.DeleteAsync($"{path}/{draft.Id}", draft.ETag), Pharmacy.Owner.PostAsync($"{path}/{draft.Id}/{(kind == "opening-balances" ? "post" : "submit")}", key: Key()));

            var (discard, posting) = (Answer(answers[0]), Answer(answers[1]));
            var movements = await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_movements WHERE source_document_id = @d", ("d", draft.Id));
            var documents = await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_documents WHERE id = @d", ("d", draft.Id));
            if (discard.Status == 204)
            {
                (posting, movements, documents).Should().Be(((404, "COMMON.NOT_FOUND"), 0L, 0L));
            }
            else
            {
                (discard, posting.Status, movements, documents).Should().Be(((409, "INVENTORY.INVALID_STATE_TRANSITION"), 200, 1L, 1L));
            }
        }
    }

    /// <summary>A small document of each kind with one line.</summary>
    private async Task<(string Path, object Body)> DocumentAsync(string kind)
    {
        var medicine = await MedicineAsync();
        return ($"{Url}/{kind}", kind switch
        {
            "opening-balances" => new { lines = new[] { new { medicineId = medicine, batchNumber = "OB1", expiry = "05/2031", unitCost = 5, units = 10 } } },
            "write-offs" => new { type = "Damaged", lines = new[] { Damaged(await Pharmacy.BatchAsync(medicine, 10), 1) } },
            _ => new { lines = new[] { Correct(await Pharmacy.BatchAsync(medicine, 10), 1) } },
        });
    }

    private static object Found(Guid medicine, string number, decimal? price = null, decimal cost = 1, string expiry = "10/2031")
        => new { quantity = 1, reasonCode = "FoundStock", newBatch = new { medicineId = medicine, batchNumber = number, expiry, unitCost = cost, sellingPriceOverride = price } };

    [Fact] // US-04-11-AC6, BR-04-012: the user has to see which line has the wrong price
    public async Task A_refused_price_of_found_stock_names_its_line_in_the_document()
    {
        var medicine = await MedicineAsync();
        var known = await Pharmacy.BatchAsync(medicine, 10, cost: 1);
        await SubmitAsync(Adjustments, (await AdjustAsync(Found(medicine, "P1", 90))).Id);
        var draft = await AdjustAsync(Correct(known, 1), Found(medicine, "P2"), Found(medicine, "P1", 95));

        var refused = await SubmitAsync(Adjustments, draft.Id);

        refused.Status.Should().Be(400, refused.Text);
        refused["errors"].EnumerateObject().Select(e => (e.Name, e.Value[0].GetString())).Should().Equal(("lines[2].newBatch.sellingPriceOverride", "INVENTORY.SELLING_PRICE_INVALID"));
    }

    [Fact] // US-04-11-AC6, BR-04-012: the second price would be lost silently
    public async Task Found_stock_of_one_batch_cannot_have_two_prices()
    {
        var medicine = await MedicineAsync();
        var draft = await AdjustAsync(Found(medicine, "P1", 90), Found(medicine, "P1", 95));

        (await SubmitAsync(Adjustments, draft.Id)).FieldError("lines[1].newBatch.sellingPriceOverride").Should().Be("INVENTORY.SELLING_PRICE_INVALID");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = @m", ("m", medicine))).Should().Be(0);
    }

    [Fact] // BR-04-036: a price of its own needs the same permission here as on the page of the batch
    public async Task Only_somebody_who_may_change_prices_gives_found_stock_a_price()
    {
        var medicine = await MedicineAsync();
        var (keeper, manager) = (await Pharmacy.UserAsync("INVENTORY"), await Pharmacy.UserAsync("MANAGER"));

        var refused = await keeper.PostAsync(Adjustments, new { lines = new[] { Found(medicine, "P1"), Found(medicine, "P2", 90) } });

        Answer(refused).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        refused["errors"].EnumerateObject().Select(e => (e.Name, e.Value[0].GetString())).Should().Equal(("lines[1].newBatch.sellingPriceOverride", "IDENTITY.PERMISSION_DENIED"));
        var draft = await DraftAsync(Adjustments, new { lines = new[] { Found(medicine, "P1") } }, keeper);
        Answer(await keeper.PutAsync($"{Adjustments}/{draft.Id}", new { lines = new[] { Found(medicine, "P1", 90) } }, draft.ETag)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        Answer(await keeper.PutAsync($"{Adjustments}/{draft.Id}", new { lines = new[] { Found(medicine, "P1", 90) } }, "\"1\"")).Should().Be((412, "COMMON.CONCURRENCY_CONFLICT"));
        (await manager.PutAsync($"{Adjustments}/{draft.Id}", new { lines = new[] { Found(medicine, "P1", 90) } }, draft.ETag)).Status.Should().Be(200);
    }

    [Fact] // BR-04-036: the price was allowed when it was entered, and only for that batch
    public async Task A_price_that_a_manager_entered_stays_when_somebody_else_edits_and_submits_the_draft()
    {
        var (medicine, other) = (await MedicineAsync(), await MedicineAsync());
        var keeper = await Pharmacy.UserAsync("INVENTORY");
        var draft = await DraftAsync(Adjustments, new { lines = new[] { Found(medicine, "P1", 90) } }, await Pharmacy.UserAsync("MANAGER"));
        var url = $"{Adjustments}/{draft.Id}";
        foreach (var changed in new[] { Found(medicine, "P1", 91), Found(medicine, "P2", 90), Found(medicine, "P1", 90, expiry: "11/2031"), Found(other, "P1", 90) })
        {
            Answer(await keeper.PutAsync(url, new { lines = new[] { changed } }, draft.ETag)).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        }

        var edited = await keeper.PutAsync(url, new { note = "Counted again", lines = new[] { Found(other, "N1"), Found(medicine, "p1", 90, cost: 2) } }, draft.ETag);

        edited.Status.Should().Be(200, edited.Text);
        (await SubmitAsync(Adjustments, draft.Id, user: keeper))["status"].GetString().Should().Be("Posted");
        (await Pharmacy.ScalarAsync<decimal>("SELECT selling_price_override FROM inventory.batches WHERE medicine_id = @m", ("m", medicine))).Should().Be(90);
        var without = await DraftAsync(Adjustments, new { lines = new[] { Found(medicine, "P3", 90) } });
        (await keeper.PutAsync($"{Adjustments}/{without.Id}", new { lines = new[] { Found(medicine, "P3") } }, without.ETag)).Status.Should().Be(200, "nobody needs a permission to leave the price out");
    }

    [Fact] // FR-04-038, BR-04-012: the form says it before the draft is submitted
    public async Task The_price_after_a_reclassification_is_known_before_it()
    {
        var medicine = await MedicineAsync();
        var expiry = new DateOnly(2031, 10, 31);
        var source = await Pharmacy.BatchAsync(medicine, 10, expiry, number: "R1");
        await Pharmacy.BatchAsync(medicine, 10, expiry, number: "R2", price: 95);
        await Pharmacy.BatchAsync(medicine, 10, expiry, cost: 99, number: "R3", price: 95);
        async Task<(bool, decimal?, decimal?)> Target(string query, Guid? batch = null)
        {
            var target = await Pharmacy.Owner.GetAsync($"{Url}/batches/{batch ?? source}/reclassification-target?{query}");
            target.Status.Should().Be(200, target.Text);
            decimal? Price(string name) => target[name].ValueKind == System.Text.Json.JsonValueKind.Null ? null : target[name].GetDecimal();
            return (target["exists"].GetBoolean(), Price("currentPrice"), Price("targetPrice"));
        }

        (await Target("batchNumber=r2")).Should().Be((true, null, 95m));
        (await Target("batchNumber=R2&expiry=10/2031")).Should().Be((true, null, 95m));
        (await Target("batchNumber=R2&expiry=11/2031")).Should().Be((false, null, null));
        (await Target("batchNumber=R3")).Should().Be((false, null, null), "another cost makes another batch");
        (await Target("batchNumber=R1")).Should().Be((false, null, null), "it is the batch itself");
        (await Pharmacy.Owner.GetAsync($"{Url}/batches/{source}/reclassification-target?expiry=13/2031")).FieldError("expiry").Should().Be("INVENTORY.EXPIRY_DATE_INVALID");
        (await Pharmacy.Owner.GetAsync($"{Url}/batches/{Guid.NewGuid()}/reclassification-target?batchNumber=R2")).Code.Should().Be("COMMON.NOT_FOUND");
        (await (await Pharmacy.UserAsync("CASHIER")).GetAsync($"{Url}/batches/{source}/reclassification-target?batchNumber=R2")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");

        await SubmitAsync(Adjustments, (await AdjustAsync(new { batchId = source, quantity = 3, reasonCode = "Reclassification", newBatch = new { batchNumber = "R2" } })).Id);
        (await Pharmacy.ScalarAsync<int>("SELECT l.on_hand FROM inventory.batch_balances l JOIN inventory.batches b ON b.id = l.batch_id WHERE b.medicine_id = @m AND b.batch_number = 'R2'", ("m", medicine))).Should().Be(13);
    }

    [Theory] // US-04-11-AC4: a submitted document cannot be edited, so the approver could only reject one that is impossible
    [InlineData("expiry", "INVENTORY.BATCH_EXPIRY_MISMATCH")]
    [InlineData("price", "COMMON.VALIDATION_FAILED")]
    [InlineData("inactive", "INVENTORY.MEDICINE_INACTIVE")]
    public async Task Found_stock_that_cannot_be_posted_does_not_wait_for_approval(string problem, string code)
    {
        var medicine = await MedicineAsync();
        await SubmitAsync(Adjustments, (await AdjustAsync(Found(medicine, "P1", 90, cost: 900))).Id);
        var draft = await AdjustAsync(Found(medicine, "P1", problem == "price" ? 95 : null, 900, problem == "expiry" ? "11/2031" : "10/2031"), Found(medicine, "P2", cost: 900));
        if (problem == "inactive")
        {
            await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @m", ("m", medicine));
        }

        (await SubmitAsync(Adjustments, draft.Id)).Code.Should().Be(code);
        (await Pharmacy.Owner.GetAsync($"{Adjustments}/{draft.Id}"))["status"].GetString().Should().Be("Draft");
    }

    [Fact] // US-04-11-AC2: the check before the approval leaves nothing behind
    public async Task Waiting_found_stock_creates_no_batch_before_the_approval()
    {
        var medicine = await MedicineAsync();
        var draft = await AdjustAsync(Found(medicine, "W1", cost: 5000));

        (await SubmitAsync(Adjustments, draft.Id))["status"].GetString().Should().Be("PendingApproval");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = @m", ("m", medicine))).Should().Be(0);
        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(0);

        (await (await Pharmacy.UserAsync("MANAGER")).PostAsync($"{Adjustments}/{draft.Id}/approve", key: Key())).Status.Should().Be(200);
        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(1);
    }

    [Theory] // US-04-11, US-04-13, US-04-09: nobody posts lines they have not seen
    [InlineData("adjustments")]
    [InlineData("write-offs")]
    [InlineData("opening-balances")]
    public async Task A_draft_that_was_changed_since_is_not_submitted(string kind)
    {
        var (path, body) = await DocumentAsync(kind);
        var draft = await DraftAsync(path, body);
        var url = $"{path}/{draft.Id}/{(kind == "opening-balances" ? "post" : "submit")}";
        var edited = await Pharmacy.Owner.PutAsync($"{path}/{draft.Id}", body, draft.ETag);
        var key = Key();

        Answer(await Pharmacy.Owner.PostAsync(url, ifMatch: draft.ETag, key: key)).Should().Be((412, "COMMON.CONCURRENCY_CONFLICT"));
        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(0);
        (await Pharmacy.Owner.PostAsync(url, ifMatch: edited.ETag, key: key)).Status.Should().Be(200);
        (await Pharmacy.Owner.PostAsync(url, ifMatch: edited.ETag, key: key)).Status.Should().Be(200, "a repeated request gets the first answer");
        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(1);
    }

    [Fact] // BR-G-28: whoever wrote the lines, not only who began the draft or sent it
    public async Task Whoever_changed_the_draft_cannot_approve_it()
    {
        var (keeper, manager, second) = (await Pharmacy.UserAsync("INVENTORY"), await Pharmacy.UserAsync("MANAGER"), await Pharmacy.UserAsync("MANAGER"));
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 100, cost: 480);
        var draft = await DraftAsync(Adjustments, new { lines = new[] { Correct(batch, 1) } }, keeper);
        var changed = await manager.PutAsync($"{Adjustments}/{draft.Id}", new { lines = new[] { Correct(batch, 50) } }, draft.ETag);
        changed.Status.Should().Be(200, changed.Text);
        changed = await keeper.PutAsync($"{Adjustments}/{draft.Id}", new { lines = new[] { Correct(batch, 51) } }, changed.ETag); // the last change does not hide the one before
        (await SubmitAsync(Adjustments, draft.Id, user: keeper))["status"].GetString().Should().Be("PendingApproval");

        Answer(await manager.PostAsync($"{Adjustments}/{draft.Id}/approve", key: Key())).Should().Be((403, "INVENTORY.SELF_APPROVAL_NOT_ALLOWED"));
        (await second.PostAsync($"{Adjustments}/{draft.Id}/approve", key: Key())).Status.Should().Be(200);
    }
}
