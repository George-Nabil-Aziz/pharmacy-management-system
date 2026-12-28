using System.Globalization;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.IntegrationTests;

/// <summary>US-03-14, US-03-15: medicines from a file. A preview changes nothing; an import is all or nothing and can be repeated.</summary>
public sealed class CatalogImportTests(TestPharmacy pharmacy, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<TestPharmacy>
{
    private const string Imports = "/api/v1/catalog/imports";
    private const string Header = "barcodes,tradeNameEn,category,dosageForm,packSize,baseUnitNameEn,sellingPrice";
    private static readonly string[] Written = ["catalog.medicines", "catalog.medicine_barcodes", "catalog.medicine_ingredients", "catalog.medicine_prices", "catalog.medicine_price_history",
        "catalog.medicine_categories", "catalog.manufacturers", "catalog.active_ingredients", "catalog.dosage_forms", "catalog.medicine_code_counters", "platform.audit_logs"];

    private static readonly string[] OutcomeNames = ["create", "update", "unchanged", "error"];

    private static long _barcode = 100_000_000;

    /// <summary>A barcode with a correct check digit that no other test uses.</summary>
    private static string Gtin()
    {
        var digits = "622" + Interlocked.Increment(ref _barcode).ToString(CultureInfo.InvariantCulture);
        var sum = digits.Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum();
        return digits + ((10 - (sum % 10)) % 10).ToString(CultureInfo.InvariantCulture);
    }

    private Task<ApiResponse> SendAsync(string csv, bool dryRun = true, object? options = null, string? key = null, TestUser? user = null, string name = "medicines.csv")
        => SendAsync(Encoding.UTF8.GetBytes(csv), dryRun, options, key, user, name);

    private async Task<ApiResponse> SendAsync(byte[] csv, bool dryRun = true, object? options = null, string? key = null, TestUser? user = null, string name = "medicines.csv")
    {
        using var form = new MultipartFormDataContent { { new ByteArrayContent(csv), "file", name }, { new StringContent(dryRun ? "true" : "false"), "dryRun" } };
        foreach (var (option, value) in JsonSerializer.SerializeToNode(options ?? new { }, JsonSerializerOptions.Web)!.AsObject())
        {
            form.Add(new StringContent(value!.ToString()), option);
        }

        return await (user ?? pharmacy.Owner).PostAsync(Imports, form, key: key ?? Guid.NewGuid().ToString());
    }

    private async Task<ApiResponse> AcceptedAsync(string csv, bool dryRun = true, object? options = null)
    {
        var job = await SendAsync(csv, dryRun, options);
        job.Status.Should().Be(202, job.Text);
        return job;
    }

    private async Task<List<JsonElement>> RowsAsync(ApiResponse job, string query = "")
        => [.. (await pharmacy.Owner.GetAsync($"{Imports}/{(job.Status == 422 ? job["jobId"].GetGuid() : job.Id)}/rows?pageSize=100{query}"))["items"].EnumerateArray()];

    /// <summary><c>row outcome column:code,…</c> of every row.</summary>
    private async Task<List<string>> OutcomesAsync(ApiResponse job)
        => [.. (await RowsAsync(job)).Select(r => $"{r.GetProperty("row").GetInt32()} {r.GetProperty("outcome").GetString()} {string.Join(',', r.GetProperty("errors").EnumerateArray().Select(e => $"{e.GetProperty("column").GetString()}:{e.GetProperty("code").GetString()}"))}".TrimEnd())];

    private static string Counts(ApiResponse job)
        => string.Join(' ', OutcomeNames.Select(c => job["counts"].GetProperty(c).GetInt32()));

    private async Task<string> SnapshotAsync()
    {
        var counts = new List<string>();
        foreach (var table in Written)
        {
            counts.Add($"{table} {await pharmacy.ScalarAsync<string>($"SELECT count(*) || ' ' || COALESCE(md5(string_agg(t::text, '|' ORDER BY t::text)), '') FROM {table} t")}");
        }

        return string.Join('\n', counts);
    }

    private async Task<string> CategoryNameAsync()
    {
        var name = CatalogData.Unique("Shelf");
        await pharmacy.CategoryAsync(name);
        return name;
    }

    [Fact] // US-03-14-AC1, TS-03-078 (XLSX: DEFERRED-SCOPE §5)
    public async Task The_template_has_every_column_and_an_example_that_is_never_imported()
    {
        using var client = pharmacy.Client();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Imports}/template");
        request.Headers.Authorization = new("Bearer", pharmacy.Owner.Token);
        using var response = await client.SendAsync(request);
        var bytes = await response.Content.ReadAsByteArrayAsync();

        response.Content.Headers.ContentType!.MediaType.Should().Be("text/csv");
        bytes[..3].Should().Equal(0xEF, 0xBB, 0xBF);
        var text = Encoding.UTF8.GetString(bytes[3..]);
        text.Split("\r\n")[0].Split(',').Should().BeEquivalentTo("code", "tradeNameEn", "tradeNameAr", "genericName", "category", "manufacturer", "dosageForm", "strengthText", "ingredients", "packSize",
            "baseUnitNameEn", "baseUnitNameAr", "allowSplitPack", "prescriptionClass", "taxCategory", "storageCondition", "protectFromLight", "storageInstructionsEn", "storageInstructionsAr", "defaultMinStock",
            "barcodes", "sellingPrice", "baseUnitPrice", "lastPurchaseCost", "descriptionEn", "descriptionAr", "status");
        text.Split("\r\n").Where(l => l.Length > 0).Should().HaveCount(2);

        var job = await AcceptedAsync(text, options: new { createMissingReferenceData = true });
        (await OutcomesAsync(job)).Should().Equal(["2 Error code:CATALOG.IMPORT_EXAMPLE_ROW"], "everything else in the example is right");
        (await pharmacy.Owner.GetAsync($"{Imports}/template?format=xlsx")).FieldError("format").Should().Be("COMMON.INVALID_ENUM");
    }

    [Fact] // US-03-14-AC2, TS-03-079, BR-03-018
    public async Task A_preview_says_what_would_happen_and_changes_nothing()
    {
        var category = await CategoryNameAsync();
        var (same, changed, added) = (Gtin(), Gtin(), Gtin());
        await AcceptedAsync($"{Header}\n{same},Same {same},{category},TABLET,20,tablet,50\n{changed},Changed {changed},{category},TABLET,20,tablet,50", dryRun: false);
        var before = await SnapshotAsync();

        var job = await AcceptedAsync($"\uFEFF{Header.Replace(',', ';')}\r\n{same};Same {same};{category};قرص;20;tablet;50.00\r\n{changed};Changed {changed};{category};tablet;20;tablet;٥٥٫٥\r\n;;;;;;\r\n{added};New {added};{category};TABLET;20;tablet;12.5\r\n{Gtin()};;{category};TABLET;0;tablet;12.5");

        (job["status"].GetString(), job["dryRun"].GetBoolean(), job["totalRows"].GetInt32(), Counts(job)).Should().Be(("CompletedWithErrors", true, 4, "1 1 1 1"));
        (await OutcomesAsync(job)).Should().Equal("2 Unchanged", "3 Update", "5 Create", "6 Error tradeNameEn:COMMON.REQUIRED,packSize:COMMON.OUT_OF_RANGE");
        var update = (await RowsAsync(job, "&outcome=Update")).Single();
        update.GetProperty("name").GetString().Should().Be($"Changed {changed}");
        update.GetProperty("changes").EnumerateArray().Select(c => $"{c.GetProperty("column")} {c.GetProperty("from")} {c.GetProperty("to")}").Should().Equal("sellingPrice 50 55.5");
        (await SnapshotAsync()).Should().Be(before);
        (await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}")).Text.Should().Be(job.Text);

        var report = await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}/report");
        report.Text.Should().Contain("6,Error").And.Contain("tradeNameEn").And.Contain("COMMON.REQUIRED").And.Contain("هذا الحقل مطلوب");
    }

    [Fact] // US-03-15-AC1, US-03-15-AC2, FR-03-044: the same data and history as a medicine from the form
    public async Task An_import_creates_complete_medicines()
    {
        var (barcode, category, cost) = (Gtin(), CatalogData.Unique("Pain"), "2.25");
        var csv = $"""
            code,tradeNameEn,tradeNameAr,genericName,category,manufacturer,dosageForm,strengthText,ingredients,packSize,baseUnitNameEn,baseUnitNameAr,allowSplitPack,prescriptionClass,taxCategory,storageCondition,protectFromLight,defaultMinStock,barcodes,sellingPrice,baseUnitPrice,lastPurchaseCost,status
            imp-1,Kapsofen {category},كبسوفين,Paracetamol,Medicines {category} > {category},Maker {category},capsule,,Para {category}:500:MG;Caff {category}:65:mg,24,capsule,كبسولة,true,controlled,default,refrigerated2to8c,TRUE,48,"{barcode};INT:shelf-{category[^6..]}",72.5,3.25,{cost},Active
            """;

        var job = await AcceptedAsync(csv, dryRun: false, new { createMissingReferenceData = true });

        (job["status"].GetString(), Counts(job)).Should().Be(("Completed", "1 0 0 0"));
        job["newReferenceData"].EnumerateArray().Select(n => $"{n.GetProperty("kind")} {n.GetProperty("name")}").Should().BeEquivalentTo(
            $"category Medicines {category}", $"category Medicines {category} > {category}", $"manufacturer Maker {category}", $"ingredient Para {category}", $"ingredient Caff {category}");
        var medicine = await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/by-barcode/{barcode}");
        medicine.Status.Should().Be(200, medicine.Text);
        (medicine["code"].GetString(), medicine["strengthText"].GetString(), medicine["prescriptionClass"].GetString(), medicine["storageCondition"].GetString(), medicine["packSize"].GetInt32(), medicine["defaultMinStock"].GetInt32())
            .Should().Be(("IMP-1", "500 mg / 65 mg", "Controlled", "Refrigerated2To8C", 24, 48));
        (medicine["protectFromLight"].GetBoolean(), medicine["allowSplitPack"].GetBoolean(), medicine["lastPurchaseCost"].GetDecimal(), medicine["price"].GetProperty("packPrice").GetDecimal(), medicine["price"].GetProperty("baseUnitPrice").GetDecimal())
            .Should().Be((true, true, 2.25m, 72.5m, 3.25m));
        medicine["barcodes"].EnumerateArray().Select(b => (b.GetProperty("format").GetString(), b.GetProperty("source").GetString(), b.GetProperty("isPrimary").GetBoolean())).Should().Equal(("Gtin", "Import", true), ("Internal", "Import", false));
        (await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/search?q={Uri.EscapeDataString("كَبسوفين")}"))["items"].EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).Should().Contain(medicine.Id);
        (await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/search?q=caff+{category.Split(' ')[1]}"))["items"].EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).Should().Contain(medicine.Id);
        (await pharmacy.AuditCountAsync("CATALOG.MEDICINE_CREATED", medicine.Id)).Should().Be(1);
        (await pharmacy.AuditCountAsync("CATALOG.MEDICINES_IMPORTED", job.Id)).Should().Be(1);
        (await pharmacy.ScalarAsync<string>("SELECT string_agg(change_type || ' ' || new_pack_price, ',') FROM catalog.medicine_price_history WHERE medicine_id = @m", ("m", medicine.Id))).Should().Be("Initial 72.5000");
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = @m", ("m", medicine.Id))).Should().Be(0, "an import never creates stock");
    }

    [Fact] // FR-03-037, FR-03-044, SPEC-03 §8.6: an empty cell changes nothing, barcodes are added, ingredients replaced
    public async Task An_import_updates_only_what_the_file_says()
    {
        var (first, second, category) = (Gtin(), Gtin(), await CategoryNameAsync());
        var made = await pharmacy.MedicineAsync(new { tradeNameEn = "Before " + first, tradeNameAr = "قبل", packSize = 24, barcodes = new[] { new { code = first, format = "Gtin" } }, price = new { packPrice = 72, baseUnitPrice = 4 } });
        var row = $"{first};{second}";

        var job = await AcceptedAsync($"{Header},ingredients,prescriptionClass,allowSplitPack,status,lastPurchaseCost\n\"{row}\",After {first},,,12,,80,New {category}:5:mg,OTC,FALSE,Inactive,9", dryRun: false, new { createMissingReferenceData = true });

        Counts(job).Should().Be("0 1 0 0", job.Text);
        var after = await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/{made.Id}");
        (after["tradeNameEn"].GetString(), after["tradeNameAr"].GetString(), after["categoryId"].GetGuid(), after["packSize"].GetInt32(), after["strengthText"].GetString(), after["prescriptionClass"].GetString(), after["status"].GetString())
            .Should().Be(("After " + first, "قبل", made["categoryId"].GetGuid(), 12, "5 mg", "OTC", "Inactive"));
        (after["price"].GetProperty("packPrice").GetDecimal(), after["price"].GetProperty("baseUnitPrice").ValueKind, after.Body.TryGetProperty("lastPurchaseCost", out _)).Should().Be((80, JsonValueKind.Null, false), "the cost is only for new medicines");
        after["barcodes"].EnumerateArray().Select(b => b.GetProperty("code").GetString()).Should().Equal(first, second);
        after.ETag.Should().NotBe(made.ETag);
        foreach (var action in new[] { "CATALOG.PRICE_CHANGED", "CATALOG.MEDICINE_REGULATORY_FLAGS_CHANGED", "CATALOG.PACK_SIZE_CHANGED", "CATALOG.BARCODE_ADDED", "CATALOG.MEDICINE_DEACTIVATED" })
        {
            (await pharmacy.AuditCountAsync(action, made.Id)).Should().BePositive(action);
        }

        var history = (await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/{made.Id}/price-history"))["items"][0];
        (history.GetProperty("changeType").GetString(), history.GetProperty("oldPackPrice").GetDecimal(), history.GetProperty("newPackPrice").GetDecimal(), history.GetProperty("reason").GetString()).Should().Be(("Import", 72, 80, "medicines.csv"));
        (await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/search?q={first}&includeInactive=true"))["items"][0].GetProperty("tradeNameEn").GetString().Should().Be("After " + first);
    }

    [Fact] // SPEC-03 §8.6, decision R-8: an empty cell changes nothing, so single units would sell at the old price without a word
    public async Task A_preview_notes_a_unit_price_that_stays_when_only_the_pack_price_changes()
    {
        async Task<string> OwnPriceAsync(decimal? unit)
        {
            var barcode = Gtin();
            await pharmacy.MedicineAsync(new { tradeNameEn = "Unit " + barcode, packSize = 24, barcodes = new[] { new { code = barcode, format = "Gtin" } }, price = new { packPrice = 72, baseUnitPrice = unit } });
            return barcode;
        }

        var (stays, given, none, same, noSplit) = (await OwnPriceAsync(4.25m), await OwnPriceAsync(4), await OwnPriceAsync(null), await OwnPriceAsync(4), await OwnPriceAsync(4));
        var csv = $"{Header},baseUnitPrice,allowSplitPack\n{stays},,,,,,80,,\n{given},,,,,,80,4,\n{none},,,,,,80,,\n{same},Renamed {same},,,,,72,,\n{noSplit},,,,,,80,,FALSE\n{Gtin()},Wrong,No category,TABLET,1,tablet,5,,";

        var job = await AcceptedAsync(csv);

        (Counts(job), job["unitPriceStays"].GetInt32()).Should().Be(("0 5 0 1", 1), "a note is no error");
        static string? Note(JsonElement row) => row.GetProperty("changes").EnumerateArray().Select(c => c.GetProperty("unitPriceStays").GetString()).SingleOrDefault(n => n is not null);
        (await RowsAsync(job)).Select(Note).Should().Equal("4.25", null, null, null, null, null);
        var noted = await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}/rows?unitPriceStays=true");
        (noted["totalCount"].GetInt32(), noted["items"].EnumerateArray().Single().GetProperty("row").GetInt32()).Should().Be((1, 2));
        (await RowsAsync(job, "&unitPriceStays=true&outcome=Error")).Should().BeEmpty();
        (await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}")).Text.Should().Be(job.Text);
        (await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}/report")).Text.Split("\r\n").Where(l => l.Contains("سعر الوحدة")).Should().ContainSingle().Which.Should().StartWith("2,Update,").And.Contain("sellingPrice,72,80,,").And.Contain("(4.25)");

        (await AcceptedAsync(csv, dryRun: false, new { mode = "SkipInvalid" }))["unitPriceStays"].GetInt32().Should().Be(1);
        (await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/by-barcode/{stays}"))["price"].GetProperty("baseUnitPrice").GetDecimal().Should().Be(4.25m);
    }

    [Fact] // US-03-15-AC2, TS-03-083
    public async Task One_wrong_row_stops_everything_unless_wrong_rows_are_left_out()
    {
        var (good, category) = (Gtin(), CatalogData.Unique("Only when saved"));
        var csv = $"{Header}\n{good},Good {good},{category},TABLET,20,tablet,50\n{Gtin()},Bad,Only for the wrong row {category},TABLET,20,tablet,-1";
        var before = await SnapshotAsync();

        var refused = await SendAsync(csv, dryRun: false, new { createMissingReferenceData = true });

        (refused.Status, refused.Code).Should().Be((422, "CATALOG.IMPORT_HAS_ERRORS"), refused.Text);
        (await SnapshotAsync()).Should().Be(before);
        var job = await pharmacy.Owner.GetAsync($"{Imports}/{refused["jobId"].GetGuid()}");
        (job["status"].GetString(), job["failureCode"].GetString(), Counts(job)).Should().Be(("Failed", "CATALOG.IMPORT_HAS_ERRORS", "1 0 0 1"));

        var skipped = await AcceptedAsync(csv, dryRun: false, new { createMissingReferenceData = true, mode = "SkipInvalid" });

        (skipped["status"].GetString(), Counts(skipped)).Should().Be(("CompletedWithErrors", "1 0 0 1"));
        (await OutcomesAsync(skipped)).Should().Equal("2 Create", "3 Error sellingPrice:CATALOG.PRICE_INVALID");
        (await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/by-barcode/{good}")).Status.Should().Be(200);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM catalog.medicine_categories WHERE name_en LIKE 'Only for the wrong row%'")).Should().Be(0);
    }

    [Theory] // US-03-15-AC3, TS-03-084, FR-03-037
    [InlineData("barcode")]
    [InlineData("code")]
    public async Task The_same_file_twice_changes_nothing_the_second_time(string matchBy)
    {
        var (barcode, code, category) = (Gtin(), "R-" + Gtin()[^8..], CatalogData.Unique("Twice"));
        var csv = $"{Header},code,ingredients,manufacturer\n{barcode},With barcode {barcode},{category},TABLET,20,tablet,50,,\"A {category}:5:mg;B {category}:6:mg\",M {category}\n,With code {code},{category},TABLET,20,tablet,50.10,{code},,\n{Gtin()},With both {code},{category},SYRUP,1,bottle,33,{code}B,,";
        var options = new { createMissingReferenceData = true, matchBy };
        Counts(await AcceptedAsync(csv, dryRun: false, options)).Should().Be("3 0 0 0");
        var before = await SnapshotAsync();

        var again = await AcceptedAsync(csv, dryRun: false, options);

        Counts(again).Should().Be("0 0 3 0", string.Join('\n', await OutcomesAsync(again)));
        (await pharmacy.AuditCountAsync("CATALOG.MEDICINES_IMPORTED", again.Id)).Should().Be(1, "one entry for each import");
        (await SnapshotAsync()).Split('\n')[..^1].Should().Equal(before.Split('\n')[..^1], "only the import itself is recorded");
    }

    [Fact] // US-03-15-AC3, TS-03-084 (CS-11)
    public async Task A_request_that_is_repeated_or_sent_twice_at_once_imports_once()
    {
        var (barcode, key, category) = (Gtin(), Guid.NewGuid().ToString(), await CategoryNameAsync());
        var csv = $"{Header}\n{barcode},Once {barcode},{category},TABLET,20,tablet,50";

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => SendAsync(csv, dryRun: false, key: key)));
        var later = await SendAsync(csv, dryRun: false, key: key);

        answers.Should().OnlyContain(a => a.Status == 202 && a.Text == later.Text, string.Join('\n', answers.Select(a => a.Text)));
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM catalog.import_jobs WHERE id = @j", ("j", later.Id))).Should().Be(1);
        (await pharmacy.AuditCountAsync("CATALOG.MEDICINES_IMPORTED", later.Id)).Should().Be(1);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM catalog.medicines WHERE trade_name_en = @n", ("n", $"Once {barcode}"))).Should().Be(1);

        var other = await SendAsync(csv + "\n", dryRun: false, key: key); // US-03-15-AC4, TS-03-085
        (other.Status, other.Code).Should().Be((422, "COMMON.IDEMPOTENCY_KEY_REUSED"));
        var otherOption = await SendAsync(csv, dryRun: true, key: key);
        otherOption.Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REUSED");
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "a.csv" }, { new StringContent("false"), "dryRun" } };
        (await pharmacy.Owner.PostAsync(Imports, form)).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
    }

    [Fact] // FR-03-037: one import of the organization at a time
    public async Task Two_imports_at_once_never_double_a_medicine()
    {
        var category = await CategoryNameAsync();
        var csv = new StringBuilder(Header);
        for (var i = 0; i < 300; i++)
        {
            csv.Append(CultureInfo.InvariantCulture, $"\n{Gtin()},Parallel {category} {i},{category},TABLET,20,tablet,50");
        }

        var answers = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => SendAsync(csv.ToString(), dryRun: false)));

        answers.Should().Contain(a => a.Status == 202).And.OnlyContain(a => a.Status == 202 || a.Code == "CATALOG.IMPORT_IN_PROGRESS");
        answers.Where(a => a.Status == 202).Sum(a => a["counts"].GetProperty("create").GetInt32()).Should().Be(300);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM catalog.medicines WHERE trade_name_en LIKE @n", ("n", $"Parallel {category} %"))).Should().Be(300);

        var held = await pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('catalog.import:' || @o::text, 0))", ("o", pharmacy.OrganizationId));
            var refused = await SendAsync(csv.ToString());
            (refused.Status, refused.Code).Should().Be((409, "CATALOG.IMPORT_IN_PROGRESS"));
            return Pharmacy.BuildingBlocks.Domain.Result.Success();
        });
        held.IsSuccess.Should().BeTrue();
    }

    [Fact] // FR-03-037: somebody adds one of the medicines on its page while the file is read
    public async Task A_medicine_added_meanwhile_is_reported_and_not_doubled()
    {
        var (barcode, category) = (Gtin(), await CategoryNameAsync());
        var csv = $"{Header}\n{barcode},Meanwhile {barcode},{category},TABLET,20,tablet,50";
        Task<ApiResponse> import = null!;
        await pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            // The other user's medicine, not committed yet: the import does not see it, waits for its barcode and then has to look again.
            var other = await pharmacy.MedicineAsync(new { tradeNameEn = "Meanwhile " + barcode, price = new { packPrice = 50 } });
            await s.ExecuteAsync("INSERT INTO catalog.medicine_barcodes (id, organization_id, medicine_id, code, normalized_code, format, is_primary, created_by) VALUES (@id, @o, @m, @c, @n, 'Gtin', true, @u)",
                ("id", Guid.NewGuid()), ("o", pharmacy.OrganizationId), ("m", other.Id), ("c", barcode), ("n", "0" + barcode), ("u", pharmacy.OwnerId));
            import = SendAsync(csv, dryRun: false, new { confirmDuplicates = true });
            await Task.Delay(700);
            return Pharmacy.BuildingBlocks.Domain.Result.Success();
        });

        var job = await import;

        (job.Status, Counts(job)).Should().Be((202, "0 1 0 0"), job.Text); // found by its barcode the second time
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM catalog.medicines WHERE trade_name_en = @n", ("n", $"Meanwhile {barcode}"))).Should().Be(1);
    }

    [Fact] // US-03-14-AC2, VR-03-026, VR-03-027 and SPEC-03 §13.3: what a spreadsheet does to numbers, barcodes and dates
    public async Task Damaged_and_wrong_cells_are_explained()
    {
        var category = await CategoryNameAsync();
        var known = Gtin();
        await AcceptedAsync($"{Header},code\n{known},Known {known},{category},TABLET,20,tablet,50,K-{known[^6..]}", dryRun: false);
        var twice = Gtin();
        string[] rows =
        [
            $"6.22115E+12,A1,{category},TABLET,20,tablet,50,,", // 2
            $"12345678901,A2,{category},TABLET,20,tablet,50,,",
            $"{known[..^1]}{(known[^1] == '0' ? '1' : '0')},A3,{category},TABLET,20,tablet,50,,",
            $"{Gtin()},A4,{category},TABLET,20,tablet,\"12,50\",,",
            $"{Gtin()},A5,{category},TABLET,20,tablet,12,50,,extra", // 6
            $"{Gtin()},A6,{category},TABLET,10-May,tablet,50,,05-Oct",
            $"{Gtin()},########,{category},TABLET,20,tablet,50,,",
            $"{Gtin()},A8 ??????,{category},TABLET,20,tablet,50,,",
            $",A9,{category},TABLET,20,tablet,50,,", // 10
            $"{twice},A10,{category},TABLET,20,tablet,50,,",
            $"{twice},A11,{category},TABLET,20,tablet,50,,",
            $"{Gtin()},A12,No such category,PILL,20,tablet,50,,",
            $"{Gtin()},A13,{category},TABLET,2.5,tablet,0,K-{known[^6..]},", // 14
            $"{Gtin()},Known {known},{category},TABLET,20,tablet,50,,",
            $"{known},Known {known},{category},TABLET,20,tablet,90,,",
            $"INT:{known},A16,{category},TABLET,20,tablet,50,,",
            $"{Gtin()},{new string('x', 201)},{category},TABLET,20,tablet,50,has space,", // 18
        ];

        var job = await AcceptedAsync($"{Header},code,strengthText\n{string.Join('\n', rows)}");

        (await OutcomesAsync(job)).Should().Equal(
            "2 Error barcodes:CATALOG.IMPORT_BARCODE_SHORTENED",
            "3 Error barcodes:CATALOG.IMPORT_BARCODE_LENGTH",
            "4 Error barcodes:CATALOG.BARCODE_INVALID_CHECKSUM",
            "5 Error sellingPrice:CATALOG.IMPORT_NUMBER_INVALID",
            "6 Error :CATALOG.IMPORT_COLUMN_COUNT",
            "7 Error packSize:CATALOG.IMPORT_DATE_IN_CELL,strengthText:CATALOG.IMPORT_DATE_IN_CELL",
            "8 Error tradeNameEn:CATALOG.IMPORT_CELL_DAMAGED",
            "9 Error tradeNameEn:CATALOG.IMPORT_TEXT_LOST",
            "10 Error barcodes:CATALOG.IMPORT_KEY_REQUIRED",
            "11 Error barcodes:CATALOG.IMPORT_DUPLICATE_KEY_IN_FILE",
            "12 Error barcodes:CATALOG.IMPORT_DUPLICATE_KEY_IN_FILE",
            "13 Error category:CATALOG.REFERENCE_DATA_NOT_FOUND,dosageForm:CATALOG.REFERENCE_DATA_NOT_FOUND",
            "14 Error packSize:CATALOG.IMPORT_NUMBER_INVALID,sellingPrice:CATALOG.PRICE_INVALID,code:CATALOG.CODE_DUPLICATE",
            "15 Error tradeNameEn:CATALOG.POSSIBLE_DUPLICATE",
            "16 Error barcodes:CATALOG.IMPORT_DUPLICATE_KEY_IN_FILE,sellingPrice:CATALOG.PRICE_CHANGE_CONFIRMATION_REQUIRED",
            "17 Error barcodes:CATALOG.IMPORT_DUPLICATE_KEY_IN_FILE",
            "18 Error tradeNameEn:COMMON.MAX_LENGTH,code:CATALOG.CODE_INVALID");
        var errors = (await RowsAsync(job)).SelectMany(r => r.GetProperty("errors").EnumerateArray()).ToList();
        errors[3].GetProperty("value").GetString().Should().Be("12,50");

        var confirmed = await AcceptedAsync($"{Header}\n{rows[13][..rows[13].LastIndexOf(",,", StringComparison.Ordinal)]}\n{rows[14][..rows[14].LastIndexOf(",,", StringComparison.Ordinal)]}", options: new { confirmDuplicates = true, confirmLargePriceChanges = true });
        (await OutcomesAsync(confirmed)).Should().Equal("2 Create", "3 Update");
    }

    [Fact] // BR-03-019, FR-03-009, FR-03-026
    public async Task A_row_that_means_two_medicines_or_changes_stock_is_refused()
    {
        var (a, b, category) = (Gtin(), Gtin(), await CategoryNameAsync());
        await AcceptedAsync($"{Header},code\n{a},One {a},{category},TABLET,20,tablet,50,C{a[^6..]}\n{b},Two {b},{category},TABLET,20,tablet,50,C{b[^6..]}", dryRun: false);
        var medicine = (await pharmacy.Owner.GetAsync($"/api/v1/catalog/medicines/by-barcode/{a}")).Id;
        var balances = $"/api/v1/branches/{pharmacy.BranchId}/inventory/opening-balances";
        var draft = await pharmacy.Owner.PostAsync(balances, new { lines = new[] { new { medicineId = medicine, batchNumber = "A1", expiry = "05/2031", unitCost = 1, units = 10 } } });
        (await pharmacy.Owner.PostAsync($"{balances}/{draft.Id}/post", key: Guid.NewGuid().ToString())).Status.Should().Be(200);

        (await OutcomesAsync(await AcceptedAsync($"{Header}\n\"{a};{b}\",,,,,,"))).Should().Equal("2 Error barcodes:CATALOG.IMPORT_AMBIGUOUS_MATCH");
        (await OutcomesAsync(await AcceptedAsync($"{Header},code\n{b},,,,,,,C{a[^6..]}", options: new { matchBy = "code" }))).Should().Equal("2 Error barcodes:CATALOG.BARCODE_DUPLICATE");
        (await OutcomesAsync(await AcceptedAsync($"{Header},status\n{a},,,,10,,,Inactive"))).Should().Equal("2 Error packSize:CATALOG.PACK_SIZE_CHANGE_BLOCKED,status:CATALOG.MEDICINE_HAS_STOCK");
        (await OutcomesAsync(await AcceptedAsync($"{Header}\n{a},,,,20,,"))).Should().Equal("2 Unchanged");
    }

    [Theory] // US-03-14-AC2, VR-03-026: the reason is a word that the page translates
    [InlineData("", 400, "CATALOG.IMPORT_FILE_INVALID", "empty", null)]
    [InlineData(Header, 400, "CATALOG.IMPORT_FILE_INVALID", "noRows", null)]
    [InlineData("barcodes,tradeNameEn\n1,2", 400, "CATALOG.IMPORT_FILE_INVALID", "missingColumn", "category")]
    [InlineData("tradeNameEn,category,dosageForm,packSize,baseUnitNameEn,sellingPrice\n1,2,3,4,5,6", 400, "CATALOG.IMPORT_FILE_INVALID", "missingColumn", "barcodes")]
    [InlineData(Header + ",price\n1,2,3,4,5,6,7,8", 400, "CATALOG.IMPORT_FILE_INVALID", "unknownColumn", "price")]
    [InlineData(Header + ",BARCODES\n1,2,3,4,5,6,7,8", 400, "CATALOG.IMPORT_FILE_INVALID", "repeatedColumn", "BARCODES")]
    [InlineData(Header + "\n\"never closed", 400, "CATALOG.IMPORT_FILE_INVALID", "notCsv", null)]
    [InlineData("\0\0", 400, "CATALOG.IMPORT_FILE_INVALID", "notCsv", null)]
    public async Task A_file_that_is_not_the_expected_csv_is_refused(string text, int status, string code, string reason, string? column)
    {
        var refused = await SendAsync(text);
        (refused.Status, refused.Code, refused["reason"].GetString(), refused.Body.TryGetProperty("column", out var c) ? c.GetString() : null).Should().Be((status, code, reason, column));
    }

    [Fact] // US-03-14-AC2: a hostile or huge file
    public async Task A_file_that_is_too_large_is_refused_before_it_is_read()
    {
        var before = GC.GetTotalAllocatedBytes();
        var large = await SendAsync(new byte[(10 * 1024 * 1024) + 1]);
        (large.Status, large.Code).Should().Be((413, "CATALOG.IMPORT_FILE_TOO_LARGE"));

        // Five million rows in ten megabytes: the reader stops after the limit.
        var rows = await SendAsync(Encoding.UTF8.GetBytes(Header + string.Concat(Enumerable.Repeat("\na", 5_000_000))));
        (rows.Status, rows.Code).Should().Be((422, "CATALOG.IMPORT_TOO_MANY_ROWS"));

        foreach (var hostile in new[] { new string(',', 10_000_000), Header + "\n" + new string(',', 10_000_000), Header + "\n\"" + new string('"', 9_999_000) })
        {
            (await SendAsync(hostile)).Status.Should().BeOneOf(400, 202);
        }

        output.WriteLine($"{(GC.GetTotalAllocatedBytes() - before) / 1_048_576} MB allocated");
        (await SendAsync(Encoding.Latin1.GetBytes(Header + "\né,b,c,d,1,e,1")))["reason"].GetString().Should().Be("notCsv", "a CSV file that Excel did not save as UTF-8");
        (await pharmacy.Owner.PostAsync(Imports, key: Guid.NewGuid().ToString())).Code.Should().Be("CATALOG.IMPORT_FILE_INVALID");
        var options = await SendAsync(Header + "\n1,2,3,4,5,6,7", options: new { matchBy = "name", mode = "Everything", createMissingReferenceData = "maybe" });
        (options.FieldError("matchBy"), options.FieldError("mode"), options.FieldError("createMissingReferenceData")).Should().Be(("COMMON.INVALID_ENUM", "COMMON.INVALID_ENUM", "COMMON.INVALID_ENUM"));
    }

    [Fact] // API-DESIGN §5: only the real web server limits a request (30 MB), before the file can be looked at
    public async Task A_request_that_the_web_server_cuts_off_is_no_failure_of_the_server()
    {
        await using var factory = pharmacy.Factory.WithWebHostBuilder(_ => { });
        factory.UseKestrel(0);
        factory.StartServer();
        using var client = factory.CreateClient();
        var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u LIMIT 1", ("u", pharmacy.OwnerId));
        var token = factory.Services.GetRequiredService<Pharmacy.Modules.Identity.Infrastructure.TokenService>().CreateAccessToken(pharmacy.OwnerId, pharmacy.OrganizationId, session);

        // Only the head of the request: an HTTP client that is still sending the file may lose the answer when the server closes the connection.
        using var connection = new System.Net.Sockets.TcpClient();
        await connection.ConnectAsync(client.BaseAddress!.Host, client.BaseAddress.Port);
        await using var stream = connection.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"POST {Imports} HTTP/1.1\r\nHost: localhost\r\nAuthorization: Bearer {token}\r\nIdempotency-Key: {Guid.NewGuid()}\r\nContent-Type: multipart/form-data; boundary=x\r\nContent-Length: 31000000\r\nConnection: close\r\n\r\n"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var (answer, buffer) = (new StringBuilder(), new byte[4096]);
        while (!answer.ToString().Contains('}', StringComparison.Ordinal) && await stream.ReadAsync(buffer, timeout.Token) is > 0 and var read)
        {
            answer.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }

        answer.ToString().Should().StartWith("HTTP/1.1 413").And.Contain("COMMON.PAYLOAD_TOO_LARGE");
    }

    [Fact] // FR-03-036: a rate is never chosen by chance
    public async Task A_name_of_two_tax_categories_is_refused_and_a_code_means_its_own()
    {
        async Task<Guid> TaxAsync(string code, string name) => (await pharmacy.Owner.PostAsync("/api/v1/catalog/tax-categories", new { code, nameEn = name, ratePercent = 5 })).Id;
        await TaxAsync("TWIN14", "Twin tax");
        var five = await TaxAsync("TWIN5", "Twin tax");
        await TaxAsync("OTHER", "TWIN5"); // later than the category whose code it has as a name
        var (category, right) = (await CategoryNameAsync(), Gtin());

        var job = await AcceptedAsync($"{Header},taxCategory\n{Gtin()},Twin {right},{category},TABLET,20,tablet,50,twin tax\n{right},Right {right},{category},TABLET,20,tablet,50,TWIN5", dryRun: false, new { mode = "SkipInvalid" });

        (await OutcomesAsync(job)).Should().Equal("2 Error taxCategory:CATALOG.IMPORT_REFERENCE_AMBIGUOUS", "3 Create");
        (await pharmacy.ScalarAsync<Guid>("SELECT m.tax_category_id FROM catalog.medicines m JOIN catalog.medicine_barcodes b ON b.medicine_id = m.id WHERE b.code = @c", ("c", right))).Should().Be(five);
    }

    [Fact] // BR-03-021: others who may import read the same report
    public async Task The_report_never_repeats_a_cost()
    {
        var job = await AcceptedAsync($"{Header},lastPurchaseCost\n{Gtin()},Cost,{await CategoryNameAsync()},TABLET,20,tablet,50,\"77,75\"");

        (await OutcomesAsync(job)).Should().Equal("2 Error lastPurchaseCost:CATALOG.IMPORT_NUMBER_INVALID");
        (await RowsAsync(job)).Single().GetRawText().Should().NotContain("77,75");
        (await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}/report")).Text.Should().NotContain("77,75");
    }

    [Fact] // FR-03-002: the next number may be the code that another row gives to a medicine
    public async Task An_automatic_code_is_never_one_that_the_same_file_gives()
    {
        var (category, old, added) = (await CategoryNameAsync(), Gtin(), Gtin());
        await AcceptedAsync($"{Header}\n{old},Old {old},{category},TABLET,20,tablet,50", dryRun: false);
        var next = $"MED-{await pharmacy.ScalarAsync<int>("SELECT last_value FROM catalog.medicine_code_counters WHERE organization_id = @o", ("o", pharmacy.OrganizationId)) + 1:D6}";

        var job = await AcceptedAsync($"code,{Header}\n{next},{old},,,,,,\n,{added},New {added},{category},TABLET,20,tablet,50", dryRun: false);

        (await OutcomesAsync(job)).Should().Equal("2 Update", "3 Create");
    }

    [Fact] // US-03-15-AC1: the report is kept for 30 days
    public async Task A_report_is_deleted_after_thirty_days()
    {
        var job = await AcceptedAsync($"{Header}\n{Gtin()},Old,No category,TABLET,20,tablet,50");
        (job["expiresAt"].GetDateTimeOffset() - job["finishedAt"].GetDateTimeOffset()).Should().Be(TimeSpan.FromDays(30));

        await pharmacy.ExecuteAsync("UPDATE catalog.import_jobs SET expires_at = now() - interval '1 second' WHERE id = @j", ("j", job.Id));
        foreach (var url in new[] { "", "/rows", "/report" })
        {
            (await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}{url}")).Code.Should().Be("CATALOG.IMPORT_JOB_NOT_FOUND", url);
        }

        await pharmacy.Factory.Services.GetServices<IBackgroundJob>().Single(j => j.Name == "catalog.import-cleanup").RunAsync(CancellationToken.None);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM catalog.import_rows WHERE job_id = @j", ("j", job.Id))).Should().Be(0);
    }

    [Fact] // SPEC-03 §17: a refused row shows what was in the file, and never as a formula
    public async Task The_report_never_runs_as_a_formula()
    {
        var job = await AcceptedAsync($"{Header}\n{Gtin()},=HYPERLINK(1),No category,TABLET,20,tablet,50");
        (await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}/report")).Text.Should().Contain("'=HYPERLINK(1)");
    }
}

/// <summary>Who may import, and what (FR-03-036).</summary>
public sealed class CatalogImportPermissionTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Imports = "/api/v1/catalog/imports";

    /// <summary>Roles are fixed, and only the owner imports. This gives the import to somebody with fewer other permissions.</summary>
    private sealed class WithImport(IActorLoader inner) : IActorLoader
    {
        public async Task<Actor?> LoadAsync(Guid userId, Guid sessionId, CancellationToken cancellationToken)
            => await inner.LoadAsync(userId, sessionId, cancellationToken) is { } actor ? actor with { Permissions = actor.Permissions.Append("catalog.medicines.import").ToHashSet() } : null;

        public Task<Actor?> LoadAsync(Guid userId, CancellationToken cancellationToken) => inner.LoadAsync(userId, cancellationToken);
    }

    private static MultipartFormDataContent Form(string csv, string createMissing = "false") => new()
    {
        { new ByteArrayContent(Encoding.UTF8.GetBytes(csv)), "file", "medicines.csv" }, { new StringContent("true"), "dryRun" }, { new StringContent(createMissing), "createMissingReferenceData" },
    };

    [Fact] // US-03-14-AC4, US-03-15-AC4, TS-03-081, TS-03-085: as granted today, only the owner imports
    public async Task Only_the_owner_imports()
    {
        foreach (var role in new[] { "MANAGER", "PHARMACIST", "INVENTORY", "CASHIER", "ACCOUNTANT" })
        {
            var user = await pharmacy.UserAsync(role, allBranches: true);
            (await user.GetAsync(Imports + "/template")).Code.Should().Be("IDENTITY.PERMISSION_DENIED", role);
            (await user.PostAsync(Imports, Form("a"), key: Guid.NewGuid().ToString())).Code.Should().Be("IDENTITY.PERMISSION_DENIED", role);
            foreach (var part in new[] { "", "/rows", "/report" })
            {
                (await user.GetAsync($"{Imports}/{Guid.NewGuid()}{part}")).Code.Should().Be("IDENTITY.PERMISSION_DENIED", role);
            }
        }

        (await pharmacy.Owner.GetAsync($"{Imports}/{Guid.NewGuid()}")).Code.Should().Be("CATALOG.IMPORT_JOB_NOT_FOUND");
    }

    [Fact] // US-03-14-AC3, TS-03-080, FR-03-036: the same permissions as on the page of the medicine
    public async Task Columns_need_the_permission_that_the_form_needs()
    {
        await using var factory = pharmacy.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            var real = services.Last(d => d.ServiceType == typeof(IActorLoader));
            services.Remove(real);
            services.AddSingleton<IActorLoader>(sp => new WithImport((IActorLoader)(real.ImplementationInstance ?? real.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, real.ImplementationType!))));
        }));
        async Task<ApiResponse> Send(TestUser user, string csv, string createMissing = "false")
        {
            using var client = factory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, Imports) { Content = Form(csv, createMissing) };
            var session = await pharmacy.ScalarAsync<Guid>("SELECT id FROM identity.sessions WHERE user_id = @u", ("u", user.Id));
            request.Headers.Authorization = new("Bearer", factory.Services.GetRequiredService<Pharmacy.Modules.Identity.Infrastructure.TokenService>().CreateAccessToken(user.Id, pharmacy.OrganizationId, session)); // each host has its own key
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            return await TestUser.ReadAsync(await client.SendAsync(request));
        }

        var known = await pharmacy.MedicineAsync(new { code = "KNOWN", prescriptionClass = "OTC", categoryId = await pharmacy.CategoryAsync("Shelf") });
        const string header = "code,tradeNameEn,category,dosageForm,packSize,baseUnitNameEn,sellingPrice,baseUnitPrice,allowSplitPack,lastPurchaseCost,prescriptionClass,status";
        const string row = "X1,Some,Shelf,TABLET,20,tablet,50,3,TRUE,5,Controlled,Inactive";
        async Task<string> Refused(string role, string line)
        {
            var job = await Send(await pharmacy.UserAsync(role, allBranches: true), $"{header}\n{line}");
            job.Status.Should().Be(202, job.Text);
            var item = (await pharmacy.Owner.GetAsync($"{Imports}/{job.Id}/rows"))["items"][0];
            return string.Join(',', item.GetProperty("errors").EnumerateArray().Where(e => e.GetProperty("code").GetString() == "CATALOG.IMPORT_COLUMN_NOT_PERMITTED").Select(e => e.GetProperty("column").GetString()));
        }

        (await Refused("PHARMACIST", row)).Should().Be("sellingPrice,baseUnitPrice,lastPurchaseCost,status");
        (await Refused("INVENTORY", row)).Should().Be("sellingPrice,baseUnitPrice,prescriptionClass,status");
        (await Refused("INVENTORY", "KNOWN,,,,,,,,,,PrescriptionOnly,Active")).Should().Be("prescriptionClass", "it is OTC, and any change needs the permission");
        (await Refused("INVENTORY", "KNOWN,Another name,,,,,,,,,OTC,Active")).Should().Be("");
        known.Status.Should().Be(201);

        var missing = await Send(await pharmacy.UserAsync("INVENTORY"), $"{header}\n{row}", "true");
        (missing.Status, missing.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), "it may not manage the lists");
        (await Send(await pharmacy.UserAsync("CASHIER"), $"{header}\n{row}")).Code.Should().Be("IDENTITY.PERMISSION_DENIED", "a cashier may not add a medicine on its page either");
    }
}

/// <summary>NFR-03-005: 20,000 rows in 60 seconds (preview) and 180 seconds (import), measured with a pharmacy that has nothing else.</summary>
public sealed class CatalogImportPerformanceTests(TestPharmacy pharmacy, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<TestPharmacy>
{
    [Fact] // NFR-03-005, US-03-14-AC2: the largest file
    public async Task The_largest_file_is_imported_in_time()
    {
        var csv = new StringBuilder("code,barcodes,tradeNameEn,tradeNameAr,category,manufacturer,ingredients,dosageForm,packSize,baseUnitNameEn,sellingPrice\n");
        for (var i = 0; i < 20_000; i++)
        {
            csv.Append(CultureInfo.InvariantCulture, $"P{i},INT:SHELF-{i},Medicine number {i},دواء رقم {i},Medicines > Group {i % 40},Company {i % 300},Ingredient {i % 700}:{(i % 9) + 1}:mg,TABLET,20,tablet,{50 + (i % 100)}\n");
        }

        async Task<ApiResponse> Send(bool dryRun, int limit)
        {
            using var form = new MultipartFormDataContent
            {
                { new ByteArrayContent(Encoding.UTF8.GetBytes(csv.ToString())), "file", "all.csv" }, { new StringContent(dryRun ? "true" : "false"), "dryRun" }, { new StringContent("true"), "createMissingReferenceData" },
            };
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var job = await pharmacy.Owner.PostAsync("/api/v1/catalog/imports", form, key: Guid.NewGuid().ToString());
            output.WriteLine($"20,000 rows, {(dryRun ? "preview" : "import")}: {watch.ElapsedMilliseconds} ms, {(job.Status == 202 ? job["counts"].GetRawText() : job.Text)}");
            job.Status.Should().Be(202, job.Text[..Math.Min(500, job.Text.Length)]);
            watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(limit));
            return job;
        }

        (await Send(dryRun: true, 60))["counts"].GetProperty("create").GetInt32().Should().Be(20_000);
        (await Send(dryRun: false, 180))["counts"].GetProperty("create").GetInt32().Should().Be(20_000);
        (await Send(dryRun: false, 180))["counts"].GetProperty("unchanged").GetInt32().Should().Be(20_000);
        csv.Replace(",TABLET,20,", ",TABLET,24,");
        (await Send(dryRun: false, 180))["counts"].GetProperty("update").GetInt32().Should().Be(20_000);
    }
}
