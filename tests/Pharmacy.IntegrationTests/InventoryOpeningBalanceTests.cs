using System.Diagnostics;
using System.Text;
using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-09, US-04-10: the stock a branch starts with, entered or imported.</summary>
public sealed class InventoryOpeningBalanceTests(TestPharmacy pharmacy, Xunit.Abstractions.ITestOutputHelper output) : InventoryTest(pharmacy)
{
    private static readonly string[] WrittenByPosting =
        ["platform.idempotency_records", "inventory.batches", "inventory.batch_balances", "inventory.stock_movements", "org.document_sequences", "inventory.stock_documents", "platform.audit_logs"];

    private static readonly string[] WrongFields = ["lines[0].unitCost", "lines[1].medicineId", "lines[2].batchNumber", "lines[2].expiryDate", "lines[2].quantity", "lines[2].sellingPriceOverride"];

    private string Path => Url + "/opening-balances";

    private static object Line(Guid medicine, string number = "A1", string expiry = "05/2031", decimal cost = 10, int? units = 100, int? packs = null, decimal? price = null)
        => new { medicineId = medicine, batchNumber = number, expiry, unitCost = cost, units, packs, sellingPriceOverride = price };

    private async Task<ApiResponse> DraftAsync(params object[] lines)
    {
        var draft = await Pharmacy.Owner.PostAsync(Path, new { note = "First count", lines });
        draft.Status.Should().Be(201, draft.Text);
        return draft;
    }

    private Task<ApiResponse> PostDraftAsync(Guid id, string? key = null, TestUser? user = null) => (user ?? Pharmacy.Owner).PostAsync($"{Path}/{id}/post", key: key ?? Guid.NewGuid().ToString());

    private Task<ApiResponse> ImportAsync(string csv, TestUser? user = null) => ImportAsync(Encoding.UTF8.GetBytes(csv), user);

    private async Task<ApiResponse> ImportAsync(byte[] file, TestUser? user = null)
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(file), "file", "stock.csv" } };
        return await (user ?? Pharmacy.Owner).PostAsync($"{Path}/import", form);
    }

    private Task<string> CodeAsync(Guid medicine) => Pharmacy.ScalarAsync<string>("SELECT code FROM catalog.medicines WHERE id = @m", ("m", medicine));

    private Task<long> BatchCountAsync(Guid medicine) => Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = @m", ("m", medicine));

    [Fact] // US-04-09-AC1, AC2, TS-04-060
    public async Task A_posted_opening_balance_creates_the_batches()
    {
        var (first, second) = ((await Pharmacy.MedicineAsync(new { packSize = 20 })).Id, (await Pharmacy.MedicineAsync()).Id);
        var draft = await DraftAsync(Line(first, "a1 ", packs: 5, units: 3), Line(second, "B7", "2031-12-31", 4.25m, 40), Line(second, "B8", "08/2032", 4.5m, 20, price: 95));
        (draft["status"].GetString(), draft["lineCount"].GetInt32(), draft["number"].GetString()).Should().Be(("Draft", 3, null));

        var posted = await PostDraftAsync(draft.Id);

        posted.Status.Should().Be(200, posted.Text);
        posted["status"].GetString().Should().Be("Posted");
        posted["number"].GetString().Should().MatchRegex(@"^CAI01-OPB-20\d\d-\d{6}$");
        posted["value"].GetDecimal().Should().Be(1290);
        (await Pharmacy.AuditCountAsync("INVENTORY.OPENING_BALANCE_POSTED", draft.Id)).Should().Be(1);
        var detail = await Pharmacy.Owner.GetAsync($"{Path}/{draft.Id}");
        detail["lines"].EnumerateArray().Select(l => (l.GetProperty("batchNumber").GetString(), l.GetProperty("expiryDate").GetString(), l.GetProperty("quantity").GetInt32()))
            .Should().Equal(("A1", "2031-05-31", 103), ("B7", "2031-12-31", 40), ("B8", "2032-08-31", 20));
        (await Pharmacy.ScalarAsync<string>("""
            SELECT string_agg(b.batch_number || ' ' || l.on_hand || ' ' || b.status || ' ' || m.type || ' ' || COALESCE(b.selling_price_override::text, '-'), ', ' ORDER BY b.batch_number)
            FROM inventory.batches b JOIN inventory.batch_balances l ON l.batch_id = b.id JOIN inventory.stock_movements m ON m.batch_id = b.id WHERE m.source_document_id = @d
            """, ("d", draft.Id))).Should().Be("A1 103 Active OpeningBalance -, B7 40 Active OpeningBalance -, B8 20 Active OpeningBalance 95.0000");
        (await PostDraftAsync(draft.Id)).Code.Should().Be("INVENTORY.INVALID_STATE_TRANSITION");
        (await Pharmacy.Owner.GetAsync($"{Path}?status=Posted&pageSize=100"))["items"].EnumerateArray().Select(d => d.GetProperty("id").GetGuid()).Should().Contain(draft.Id);
    }

    [Fact] // BR-04-036 as for found stock: a custom role can have the opening balances without the prices (US-01-09)
    public async Task A_selling_price_needs_the_permission_for_prices()
    {
        var keeper = await Pharmacy.CustomUserAsync("inventory.opening-balances.manage", "catalog.costs.read");
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var code = await CodeAsync(medicine);

        var refused = await keeper.PostAsync(Path, new { lines = new[] { Line(medicine), Line(medicine, "A2", price: 90) } });
        (refused.Status, refused.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        refused["errors"].EnumerateObject().Select(e => e.Name).Should().Equal("lines[1].sellingPriceOverride");
        (await ImportAsync($"medicineCode;batchNumber;expiry;unitCost;quantity;sellingPriceOverride\r\n{code};A2;03/2031;4;5;90\r\n", keeper)).Status.Should().Be(422);
        (await ImportAsync($"medicineCode;batchNumber;expiry;unitCost;quantity;sellingPriceOverride\r\n{code};A2;03/2031;4;5;\r\n", keeper)).Status.Should().Be(201);

        // A price that somebody else entered stays when the draft is saved again.
        var draft = await DraftAsync(Line(medicine, "A3", price: 90));
        (await keeper.PutAsync($"{Path}/{draft.Id}", new { lines = new[] { Line(medicine, "A3", units: 7, price: 90) } }, draft.ETag)).Status.Should().Be(200);
    }

    [Fact] // US-04-09-AC3, TS-04-062, E-15, E-16
    public async Task Expired_stock_is_accepted_and_lines_of_one_batch_are_merged()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var draft = await DraftAsync(Line(medicine, "OLD", "09/2026", units: 5), Line(medicine, " old", "2026-09-30", units: 7));
        draft["lineCount"].GetInt32().Should().Be(1);
        await PostDraftAsync(draft.Id);

        var batch = (await Pharmacy.Owner.GetAsync($"{Url}/batches?medicineId={medicine}"))["items"][0];
        (batch.GetProperty("status").GetString(), batch.GetProperty("onHand").GetInt32(), batch.GetProperty("sellable").GetInt32()).Should().Be(("Expired", 12, 0));

        await PostDraftAsync((await DraftAsync(Line(medicine, "OLD", "09/2026", units: 1))).Id);
        (await Pharmacy.BalanceAsync(batch.GetProperty("id").GetGuid())).Should().Be((13, 0, 2L, "Expired"));
    }

    [Fact] // US-04-09-AC5, TS-04-064
    public async Task Every_wrong_line_is_reported_when_the_draft_is_saved()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        await Pharmacy.BatchAsync(medicine, 1, new DateOnly(2031, 1, 31), number: "KNOWN");

        var refused = await Pharmacy.Owner.PostAsync(Path, new { lines = new[] { Line(medicine, cost: -1), Line(Guid.NewGuid()), Line(medicine, "?", "13/2027", units: 0, price: 0) } });
        WrongFields.Select(refused.FieldError).Should()
            .Equal("INVENTORY.UNIT_COST_INVALID", "COMMON.NOT_FOUND", "INVENTORY.BATCH_NUMBER_INVALID", "INVENTORY.EXPIRY_DATE_INVALID", "INVENTORY.INVALID_QUANTITY", "INVENTORY.SELLING_PRICE_INVALID");

        var conflicts = await Pharmacy.Owner.PostAsync(Path, new { lines = new[] { Line(medicine, "OK"), Line(medicine, "KNOWN"), Line(medicine, "OK", price: 5) } });
        (conflicts.FieldError("lines[1].expiryDate"), conflicts.FieldError("lines[2].sellingPriceOverride")).Should().Be(("INVENTORY.BATCH_EXPIRY_MISMATCH", "INVENTORY.SELLING_PRICE_INVALID"));
        foreach (var lines in new[] { [], Enumerable.Repeat(Line(medicine), 5001).ToArray() })
        {
            (await Pharmacy.Owner.PostAsync(Path, new { lines })).FieldError("lines").Should().Be("INVENTORY.DOCUMENT_LINES_INVALID");
        }
    }

    [Fact] // US-04-09 error scenarios
    public async Task A_draft_is_replaced_only_with_its_current_etag()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var draft = await DraftAsync(Line(medicine));

        (await Pharmacy.Owner.PutAsync($"{Path}/{draft.Id}", new { lines = new[] { Line(medicine, units: 1) } })).Status.Should().Be(428);
        (await Pharmacy.Owner.PutAsync($"{Path}/{draft.Id}", new { lines = new[] { Line(medicine, units: 1) } }, "\"1\"")).Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        var changed = await Pharmacy.Owner.PutAsync($"{Path}/{draft.Id}", new { lines = new[] { Line(medicine, units: 1), Line(medicine, "A2") } }, draft.ETag);
        (changed.Status, changed["lineCount"].GetInt32()).Should().Be((200, 2));
        await PostDraftAsync(draft.Id);
        var posted = await Pharmacy.Owner.GetAsync($"{Path}/{draft.Id}");
        (await Pharmacy.Owner.PutAsync($"{Path}/{draft.Id}", new { lines = new[] { Line(medicine) } }, posted.ETag)).Code.Should().Be("INVENTORY.INVALID_STATE_TRANSITION");
    }

    [Fact] // US-04-09-AC6, TS-04-066, TS-04-179 (CS-10)
    public async Task A_failure_at_any_write_of_the_posting_leaves_no_trace()
    {
        var draft = await DraftAsync([.. (await Pharmacy.MedicinesAsync(3)).Select(m => Line(m))]);
        var key = Guid.NewGuid().ToString();

        await Pharmacy.AssertNoTraceAsync(WrittenByPosting, async () => (await PostDraftAsync(draft.Id, key)).Status.Should().Be(200));

        (await PostDraftAsync(draft.Id, key)).Status.Should().Be(200);
        (await Pharmacy.MovementCountAsync(draft.Id)).Should().Be(3);
    }

    [Fact] // US-04-09-AC6, TS-04-065, TS-04-067, TS-04-074, NFR-04-003, NFR-04-004 (CS-10, CS-11)
    public async Task Five_thousand_lines_are_posted_completely_or_not_at_all()
    {
        var medicines = await Pharmacy.MedicinesAsync(5000);
        var watch = Stopwatch.StartNew();
        var csv = new StringBuilder("medicineCode,batchNumber,expiry,unitCost,quantity\n");
        await using (var s = await Db.OpenAsync())
        {
            (await s.QueryAsync("SELECT code FROM catalog.medicines WHERE id = ANY(@ids)", r => r.GetString(0), ("ids", medicines.ToArray()))).ForEach(code => csv.Append(System.Globalization.CultureInfo.InvariantCulture, $"{code},L1,05/2031,1.5,10\n"));
        }

        var imported = await ImportAsync(csv.ToString());
        imported.Status.Should().Be(201, imported.Text[..Math.Min(500, imported.Text.Length)]);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        var (id, key) = (imported["document"].GetProperty("id").GetGuid(), Guid.NewGuid().ToString());

        await Pharmacy.DuringAsync("inventory.stock_movements", "IF NEW.batch_sequence = 1 AND nextval('public.test_fault_count') = 4999 THEN RAISE EXCEPTION 'injected fault'; END IF",
            async () => (await PostDraftAsync(id, key)).Status.Should().Be(500));
        (await Pharmacy.MovementCountAsync(id)).Should().Be(0);

        watch.Restart();
        var posted = await PostDraftAsync(id, key);
        output.WriteLine($"5,000 lines posted in {watch.ElapsedMilliseconds} ms");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(30));
        posted.Status.Should().Be(200, posted.Text);
        (await PostDraftAsync(id, key)).Text.Should().Be(posted.Text, "the answer is replayed");
        (await Pharmacy.MovementCountAsync(id)).Should().Be(5000);

        watch.Restart();
        (await Pharmacy.Owner.GetAsync($"{Url}/stock?sort=-onHandValue")).Status.Should().Be(200);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact] // US-04-10-AC1, AC4, AC5, TS-04-068, TS-04-071, TS-04-072
    public async Task A_file_becomes_a_draft()
    {
        var medicine = await Pharmacy.MedicineAsync(new { packSize = 24, barcodes = new[] { new { code = "SHELF-77", format = "Internal" } } });
        var code = medicine["code"].GetString();

        var imported = await ImportAsync($"\uFEFFUnit;medicineCode;batchNumber;expiry;unitCost;quantity;sellingPriceOverride\r\npack;{code};x1;03/2031;٤.٥;٢;\r\n;shelf-77;X1;2031-03-31;4.5000;3;\r\nbase;{code};X2;04/2031;4;5;95.5\r\n");

        imported.Status.Should().Be(201, imported.Text);
        (imported["rowsRead"].GetInt32(), imported["linesCreated"].GetInt32(), imported["merged"].GetInt32()).Should().Be((3, 2, 1));
        (await Pharmacy.Owner.GetAsync($"{Path}/{imported["document"].GetProperty("id").GetGuid()}"))["lines"].EnumerateArray()
            .Select(l => (l.GetProperty("batchNumber").GetString(), l.GetProperty("expiryDate").GetString(), l.GetProperty("unitCost").GetDecimal(), l.GetProperty("quantity").GetInt32()))
            .Should().Equal(("X1", "2031-03-31", 4.5m, 51), ("X2", "2031-04-30", 4m, 5));
        (await BatchCountAsync(medicine.Id)).Should().Be(0, "a draft is not stock");
    }

    [Fact] // US-04-10-AC2, AC5, TS-04-069, TS-04-072
    public async Task Every_wrong_row_is_reported_and_nothing_is_imported()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var code = await CodeAsync(medicine);
        var before = await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_documents");

        var refused = await ImportAsync($"medicineCode,batchNumber,expiry,unitCost,quantity\nNOPE,A1,03/2031,1,1\n{code},A1,2031-02-30,1,1\n{code},A1,03/2031,1,-5\n{code},=HYPERLINK(1),03/2031,\"12,50\",1\n{code},A9,03/2031,1,1");

        (refused.Status, refused.Code).Should().Be((422, "INVENTORY.IMPORT_VALIDATION_FAILED"));
        refused["rowErrors"].EnumerateArray().Select(e => (e.GetProperty("row").GetInt32(), e.GetProperty("column").GetString(), e.GetProperty("code").GetString())).Should().BeEquivalentTo(new[]
        {
            (2, "medicineCode", "COMMON.NOT_FOUND"), (3, "expiry", "INVENTORY.EXPIRY_DATE_INVALID"), (4, "quantity", "INVENTORY.INVALID_QUANTITY"),
            (5, "batchNumber", "INVENTORY.BATCH_NUMBER_INVALID"), (5, "unitCost", "INVENTORY.UNIT_COST_INVALID"),
        });
        refused["totalErrorCount"].GetInt32().Should().Be(5);

        var conflict = await ImportAsync($"medicineCode,batchNumber,expiry,unitCost,quantity\n{code},A1,03/2031,1,1\n{code},A1,04/2031,1,1");
        conflict["rowErrors"].EnumerateArray().Select(e => (e.GetProperty("row").GetInt32(), e.GetProperty("code").GetString())).Should().Equal((2, "INVENTORY.BATCH_EXPIRY_MISMATCH"), (3, "INVENTORY.BATCH_EXPIRY_MISMATCH"));
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.stock_documents")).Should().Be(before);
    }

    [Fact] // US-04-10-AC3, TS-04-070
    public async Task Files_that_are_not_the_expected_csv_are_refused()
    {
        const string header = "medicineCode,batchNumber,expiry,unitCost,quantity\n";
        byte[][] files =
        [
            [], new byte[(5 * 1024 * 1024) + 1], [.. "%PDF-1.7"u8, 0, 0xFF, 0xFE], Encoding.UTF8.GetBytes(header), Encoding.UTF8.GetBytes("medicineCode,expiry,unitCost,quantity\nA,B,C,D"),
            Encoding.UTF8.GetBytes("supplierCode," + header + "S,A,B,C,D,E"), Encoding.UTF8.GetBytes(header + string.Concat(Enumerable.Repeat("A,B,C,D,E\n", 5001))), Encoding.Latin1.GetBytes(header + "é,B,C,D,E"),
        ];
        foreach (var file in files)
        {
            var refused = await ImportAsync(file);
            (refused.Status, refused.Code).Should().Be((400, "INVENTORY.IMPORT_FILE_INVALID"));
            refused["reason"].GetString().Should().NotBeEmpty();
        }

        (await Pharmacy.Owner.PostAsync($"{Path}/import")).Code.Should().Be("INVENTORY.IMPORT_FILE_INVALID");
    }

    [Fact] // US-04-06-AC6, TS-04-044; the permission and branch checks of every route are in AuthorizationTests
    public async Task Posting_needs_a_key_and_a_document_of_the_branch()
    {
        var draft = await DraftAsync(Line((await Pharmacy.MedicineAsync()).Id));

        (await Pharmacy.Owner.PostAsync($"{Path}/{draft.Id}/post")).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        (await PostDraftAsync(Guid.NewGuid())).Code.Should().Be("COMMON.NOT_FOUND");
        (await Pharmacy.Owner.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/inventory/opening-balances/{draft.Id}")).Status.Should().Be(404);
    }

    [Fact] // FR-04-034, US-04-10-AC2: 12,50 without quotes moves every value after it one column on
    public async Task A_row_with_more_cells_than_columns_is_refused_with_its_row_in_the_file()
    {
        var code = await CodeAsync((await Pharmacy.MedicineAsync()).Id);

        var refused = await ImportAsync($"medicineCode,batchNumber,expiry,unitCost,quantity\n{code},A0,03/2031,4,5,\n,,,,\n{code},A1,03/2031,12,50,100\n{code},A2,03/2031,4,-5");

        refused.Status.Should().Be(422, refused.Text);
        refused["rowErrors"].EnumerateArray().Select(e => (e.GetProperty("row").GetInt32(), e.GetProperty("code").GetString()))
            .Should().Equal((4, "INVENTORY.IMPORT_COLUMN_COUNT"), (5, "INVENTORY.INVALID_QUANTITY"));
    }

    [Fact] // FR-04-032: the price of a batch in stock is changed there (US-04-14), so another one here would be lost silently
    public async Task Another_price_for_a_batch_in_stock_is_reported()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var first = await DraftAsync(Line(medicine, "P1", price: 90));
        var waiting = await DraftAsync(Line(medicine, "P1", price: 95));
        (await Pharmacy.Owner.PostAsync($"{Path}/{first.Id}/post", key: Guid.NewGuid().ToString())).Status.Should().Be(200);

        (await Pharmacy.Owner.PostAsync(Path, new { lines = new[] { Line(medicine, "P1", price: 95) } })).FieldError("lines[0].sellingPriceOverride").Should().Be("INVENTORY.SELLING_PRICE_INVALID");
        var posted = await Pharmacy.Owner.PostAsync($"{Path}/{waiting.Id}/post", key: Guid.NewGuid().ToString());
        (posted.Status, posted.FieldError("lines[0].sellingPriceOverride")).Should().Be((400, "INVENTORY.SELLING_PRICE_INVALID"));
        (await Pharmacy.Owner.PostAsync(Path, new { lines = new[] { Line(medicine, "P1"), } })).Status.Should().Be(201, "without a price the one in stock stays");
    }
}

/// <summary>Locking is final, so it needs its own pharmacy.</summary>
public sealed class InventoryOpeningBalanceLockTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    [Fact] // US-04-09-AC4, US-04-10-AC6, TS-04-063, TS-04-073
    public async Task Nothing_is_posted_after_the_opening_balances_are_closed()
    {
        var path = Url + "/opening-balances";
        var body = new { lines = new[] { new { medicineId = (await Pharmacy.MedicineAsync()).Id, batchNumber = "A1", expiry = "05/2031", unitCost = 1, units = 1 } } };
        var draft = await Pharmacy.Owner.PostAsync(path, body);
        (await Pharmacy.Owner.GetAsync(path + "/lock"))["locked"].GetBoolean().Should().BeFalse();

        var locked = await Pharmacy.Owner.PostAsync(path + "/lock");
        (locked.Status, locked["locked"].GetBoolean()).Should().Be((200, true));
        (await Pharmacy.Owner.PostAsync(path + "/lock"))["lockedAt"].GetString().Should().Be(locked["lockedAt"].GetString());
        (await Pharmacy.AuditCountAsync("INVENTORY.OPENING_BALANCE_LOCKED", Pharmacy.BranchId)).Should().Be(1);

        foreach (var refused in new[] { await Pharmacy.Owner.PostAsync($"{path}/{draft.Id}/post", key: Guid.NewGuid().ToString()), await Pharmacy.Owner.PostAsync(path, body), await Pharmacy.Owner.PostAsync(path + "/import") })
        {
            (refused.Status, refused.Code).Should().Be((409, "INVENTORY.OPENING_BALANCE_LOCKED"));
        }

        (await Pharmacy.Owner.GetAsync($"{path}/{draft.Id}")).ETag.Should().Be(draft.ETag);
        (await Pharmacy.Owner.GetAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/inventory/opening-balances/lock"))["locked"].GetBoolean().Should().BeFalse();
    }
}
