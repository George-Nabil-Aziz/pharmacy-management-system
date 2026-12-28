using System.Text;
using System.Text.Json;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Medicines as a file (US-03-16). State, download and expiry of a large one: FileExportTests.</summary>
public sealed class CatalogExportTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = Medicines + "/export";

    private static async Task<(int Status, string Text, string? Type)> FileAsync(TestUser user, string query)
    {
        using var client = user.Pharmacy.Client();
        client.DefaultRequestHeaders.Authorization = new("Bearer", user.Token);
        using var answer = await client.PostAsync(new Uri(Url + query, UriKind.Relative), null);
        var bytes = await answer.Content.ReadAsByteArrayAsync();
        var marked = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        return ((int)answer.StatusCode, Encoding.UTF8.GetString(marked ? bytes[3..] : bytes), marked ? answer.Content.Headers.ContentType?.ToString() : "without mark");
    }

    /// <summary>The rows by the names of the columns.</summary>
    private static List<Dictionary<string, string>> Rows(string csv)
    {
        var lines = Csv.Parse(csv)!;
        return [.. lines.Skip(1).Select(l => lines[0].Zip(l).ToDictionary(c => c.First, c => c.Second))];
    }

    private Task CopiesAsync(Guid medicine, int count, string prefix) => pharmacy.ExecuteAsync("""
        WITH copies AS (INSERT INTO catalog.medicines (id, organization_id, code, trade_name_en, normalized_name_en, category_id, dosage_form_id, tax_category_id, pack_size, base_unit_name_en)
            SELECT gen_random_uuid(), organization_id, @prefix || n, 'Copy ' || n, 'copy ' || n, category_id, dosage_form_id, tax_category_id, 1, 'tablet' FROM catalog.medicines, generate_series(1, @count) n WHERE id = @m RETURNING id, organization_id)
        INSERT INTO catalog.medicine_prices (organization_id, medicine_id, pack_price) SELECT organization_id, id, 1 FROM copies
        """, ("m", medicine), ("count", count), ("prefix", prefix));

    [Fact] // US-03-16-AC1, AC3, TS-03-086, TS-03-088
    public async Task A_small_result_is_answered_at_once_and_can_be_imported_again()
    {
        var owner = pharmacy.Owner;
        var parent = Unique("Medicines");
        var category = await pharmacy.CategoryAsync(Unique("Painkillers"), await pharmacy.CategoryAsync(parent));
        var (ingredient, maker) = (await pharmacy.IngredientAsync("Paracetamol Export"), await owner.PostAsync(Manufacturers, new { nameEn = "=cmd|' /C calc'!A1" }));
        var medicine = await pharmacy.MedicineAsync(new { categoryId = category, manufacturerId = maker.Id, tradeNameEn = "@Danger, \"quoted\"", tradeNameAr = "بنادول", genericName = "+1", packSize = 20, defaultMinStock = 40, price = new { packPrice = 45.5, baseUnitPrice = 2.5 } });
        var url = $"{Medicines}/{medicine.Id}";
        (await owner.PutAsync($"{url}/ingredients", new[] { new { activeIngredientId = ingredient, strengthValue = 500.5, strengthUnit = "mg", sortOrder = 1 } }, medicine.ETag)).Status.Should().Be(200);
        await owner.PostAsync($"{url}/barcodes", new { code = "4006381333931", format = "Gtin" });
        await owner.PostAsync($"{url}/barcodes", new { code = "12345678", format = "Internal" });
        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET last_purchase_cost = 1.7500 WHERE id = @m", ("m", medicine.Id));
        await pharmacy.MedicineAsync(); // of another category

        var (status, text, type) = await FileAsync(owner, $"?format=csv&categoryId={category}");

        (status, type).Should().Be((200, "text/csv; charset=utf-8"), text);
        var row = Rows(text).Should().ContainSingle().Subject;
        row["tradeNameEn"].Should().Be("'@Danger, \"quoted\"");
        (row["genericName"], row["manufacturer"]).Should().Be(("'+1", "'=cmd|' /C calc'!A1"));
        (row["tradeNameAr"], row["packSize"], row["defaultMinStock"], row["sellingPrice"], row["baseUnitPrice"], row["lastPurchaseCost"])
            .Should().Be(("بنادول", "20", "40", "45.5000", "2.5000", "1.7500"));
        row["category"].Should().StartWith($"{parent} > Painkillers");
        (row["ingredients"], row["barcodes"], row["dosageForm"], row["status"], row["allowSplitPack"]).Should().Be(("Paracetamol Export:500.5:mg", "4006381333931;INT:12345678", "TABLET", "Active", "TRUE"));
        (await pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'CATALOG.MEDICINES_EXPORTED' ORDER BY occurred_at DESC LIMIT 1")).Should().Contain("\"rowCount\": 1").And.Contain(category.ToString());

        // The columns are those of the template, so the same file imports without a change. (The protected texts would come back with their apostrophe.)
        var template = await owner.GetAsync("/api/v1/catalog/imports/template");
        Csv.Parse(text)![0].Should().Equal(Csv.Parse(template.Text.TrimStart('\uFEFF'))![0]);
        await owner.PutAsync(url, (await owner.GetAsync(url)).UpdateRequest(new { tradeNameEn = "Plain", genericName = "Plain", manufacturerId = (Guid?)null }), (await owner.GetAsync(url)).ETag);
        var again = await FileAsync(owner, $"?categoryId={category}");
        using var file = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(again.Text)), "file", "medicines.csv" }, { new StringContent("true"), "dryRun" } };
        var preview = await owner.PostAsync("/api/v1/catalog/imports", file, key: CashDrawer.NewKey());
        preview.Status.Should().BeInRange(200, 299, preview.Text);
        preview.Text.Should().Contain("\"unchanged\":1", preview.Text);
    }

    [Fact] // US-03-16-AC3, TS-03-088, BR-03-021
    public async Task Without_the_permission_the_cost_column_is_missing()
    {
        var category = await pharmacy.CategoryAsync();
        await pharmacy.MedicineAsync(new { categoryId = category });
        await using var host = pharmacy.Factory.Without("catalog.costs.read");
        using var client = await host.ClientAsync(pharmacy);
        using var answer = await client.PostAsync(new Uri($"{Url}?categoryId={category}", UriKind.Relative), null);
        var header = (await answer.Content.ReadAsStringAsync()).TrimStart('\uFEFF').Split("\r\n")[0];
        header.Should().StartWith("code,tradeNameEn").And.EndWith("status").And.NotContain("lastPurchaseCost");
        (await FileAsync(pharmacy.Owner, $"?categoryId={category}")).Text.Should().Contain("lastPurchaseCost");
    }

    [Fact] // US-03-16-AC2, TS-03-086, TS-03-087, NFR-03-006
    public async Task More_than_5000_medicines_are_written_by_a_job()
    {
        var category = await pharmacy.CategoryAsync();
        var medicine = (await pharmacy.MedicineAsync(new { categoryId = category })).Id;
        await CopiesAsync(medicine, 4_999, "EXA-");
        var direct = await FileAsync(pharmacy.Owner, $"?categoryId={category}");
        direct.Status.Should().Be(200);
        Rows(direct.Text).Should().HaveCount(5_000);

        await CopiesAsync(medicine, 1, "EXB-");
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        var queued = await manager.PostAsync($"{Url}?categoryId={category}&sort=-code");
        queued.Status.Should().Be(202, queued.Text);
        (queued["status"].GetString(), queued["kind"].GetString()).Should().Be(("Queued", "medicines"));
        await pharmacy.RunExportsAsync();

        var (content, name, _) = await manager.DownloadAsync(queued.Id);
        name.Should().Be("medicines.csv");
        var rows = Rows(Encoding.UTF8.GetString(content[3..]));
        rows.Should().HaveCount(5_001);
        rows[0]["code"].Should().StartWith("MED", "the order of the list applies");
        (await pharmacy.ScalarAsync<string>("SELECT after_json ->> 'rowCount' FROM platform.audit_logs WHERE action = 'CATALOG.MEDICINES_EXPORTED' AND after_json ->> 'exportId' = @e", ("e", queued.Id.ToString()))).Should().Be("5001");
        (await pharmacy.Owner.GetAsync($"/api/v1/exports/{queued.Id}")).Status.Should().Be(404, "it belongs to who asked for it");

        // The file has costs, so it is lost with the permission to see them.
        var own = await pharmacy.Owner.PostAsync($"{Url}?categoryId={category}");
        await pharmacy.RunExportsAsync();
        await using var host = pharmacy.Factory.Without("catalog.costs.read");
        using var client = await host.ClientAsync(pharmacy);
        using var refused = await client.GetAsync(new Uri($"/api/v1/exports/{own.Id}/file", UriKind.Relative));
        (await TestUser.ReadAsync(refused)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
    }

    [Fact] // US-03-16-AC4 and error scenarios, TS-03-089
    public async Task Exporting_needs_the_permission_and_a_valid_filter()
    {
        foreach (var role in new[] { SystemRoles.Pharmacist, SystemRoles.Cashier, SystemRoles.Accountant })
        {
            var denied = await (await pharmacy.UserAsync(role)).PostAsync(Url);
            (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"), role);
        }

        foreach (var query in new[] { "?format=xlsx", "?status=Gone", "?sort=price", "?prescriptionClass=X" })
        {
            (await pharmacy.Owner.PostAsync(Url + query)).Code.Should().Be("COMMON.VALIDATION_FAILED", query);
        }
    }
}
