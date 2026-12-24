using FluentAssertions;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Barcodes and lookup (US-03-06).</summary>
public sealed class CatalogBarcodeTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static int _counter;

    /// <summary>A valid GTIN-13 no other test uses.</summary>
    private static string Gtin()
    {
        var digits = $"622{Interlocked.Increment(ref _counter):D9}";
        var sum = digits.Reverse().Select((c, i) => (c - '0') * (i % 2 == 0 ? 3 : 1)).Sum();
        return digits + (10 - sum % 10) % 10;
    }

    private Task<ApiResponse> AddAsync(Guid medicine, string code, string format = "Gtin") => pharmacy.Owner.PostAsync($"{Medicines}/{medicine}/barcodes", new { code, format });

    private async Task<List<(Guid Id, bool IsPrimary)>> BarcodesAsync(Guid medicine)
        => [.. (await pharmacy.Owner.GetAsync($"{Medicines}/{medicine}"))["barcodes"].EnumerateArray().Select(b => (b.GetProperty("id").GetGuid(), b.GetProperty("isPrimary").GetBoolean()))];

    [Fact] // US-03-06-AC1, AC2, AC3, TS-03-040
    public async Task The_first_barcode_is_primary_and_invalid_codes_are_refused()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;

        var added = await AddAsync(medicine, "5901234123457");
        added.Status.Should().Be(201);
        (added["isPrimary"].GetBoolean(), added["source"].GetString(), added["normalizedCode"].GetString()).Should().Be((true, "Manual", "05901234123457"));
        (await pharmacy.AuditCountAsync("CATALOG.BARCODE_ADDED", medicine)).Should().Be(1);

        (await AddAsync(medicine, "5901234123458")).FieldError("code").Should().Be("CATALOG.BARCODE_INVALID_CHECKSUM");
        (await AddAsync(medicine, "59012341234")).FieldError("code").Should().Be("CATALOG.BARCODE_INVALID_FORMAT");
        (await AddAsync(medicine, "PH 0012", "Internal")).FieldError("code").Should().Be("CATALOG.BARCODE_INVALID_FORMAT");
        (await AddAsync(medicine, "PH-0012", "Internal"))["isPrimary"].GetBoolean().Should().BeFalse();
        (await AddAsync(medicine, "PH-0012", "EAN")).FieldError("format").Should().Be("COMMON.INVALID_ENUM");
        (await AddAsync(Guid.NewGuid(), Gtin())).Code.Should().Be("CATALOG.MEDICINE_NOT_FOUND");
    }

    [Fact] // US-03-06-AC4, AC8, TS-03-043, TS-03-047
    public async Task A_code_belongs_to_one_medicine_even_when_it_is_inactive()
    {
        var y = await pharmacy.MedicineAsync(new { barcodes = new[] { new { code = "036000291452", format = "Gtin" }, new { code = "PH-0099", format = "Internal" } } });
        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @id", ("id", y.Id));
        var x = await pharmacy.MedicineAsync();

        var conflict = await AddAsync(x.Id, "0036000291452");
        conflict.Status.Should().Be(409);
        conflict.Code.Should().Be("CATALOG.BARCODE_DUPLICATE");
        conflict["conflictingMedicineId"].GetGuid().Should().Be(y.Id);
        conflict["conflictingMedicineCode"].GetString().Should().Be(y["code"].GetString());
        (await AddAsync(x.Id, "0036000291452", "Internal")).Code.Should().Be("CATALOG.BARCODE_DUPLICATE", "a scan must find one medicine");

        var gtin = Gtin();
        (await AddAsync(x.Id, gtin)).Status.Should().Be(201);
        var cashier = await pharmacy.UserAsync("CASHIER");
        var active = await cashier.GetAsync($"{Medicines}/by-barcode/0{gtin}");
        (active.Id, active["status"].GetString()).Should().Be((x.Id, "Active"));
        var inactive = await cashier.GetAsync($"{Medicines}/by-barcode/ph-0099");
        (inactive.Id, inactive["status"].GetString()).Should().Be((y.Id, "Inactive"));
        (await cashier.GetAsync($"{Medicines}/by-barcode/1111111111116")).Code.Should().Be("CATALOG.BARCODE_NOT_FOUND");
    }

    [Fact] // US-03-06-AC5, TS-03-044
    public async Task The_same_code_added_twice_at_once_is_accepted_once()
    {
        var medicines = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => pharmacy.MedicineAsync()));
        var gtin = Gtin();

        var results = await Task.WhenAll(medicines.Select(m => AddAsync(m.Id, gtin)));

        results.Count(r => r.Status == 201).Should().Be(1);
        results.Where(r => r.Status != 201).Should().OnlyContain(r => r.Code == "CATALOG.BARCODE_DUPLICATE" && r.Body.GetProperty("conflictingMedicineId").GetGuid() != Guid.Empty);
    }

    [Fact] // US-03-06-AC6, TS-03-045, edge case "removing the only barcode"
    public async Task There_is_one_primary_barcode_and_the_oldest_takes_over()
    {
        var medicine = (await pharmacy.MedicineAsync(new { barcodes = Enumerable.Range(0, 3).Select(_ => new { code = Gtin(), format = "Gtin" }) })).Id;
        var ids = (await BarcodesAsync(medicine)).Select(b => b.Id).ToList();

        (await pharmacy.Owner.PutAsync($"{Medicines}/{medicine}/barcodes/{ids[2]}/primary")).Status.Should().Be(200);
        (await BarcodesAsync(medicine)).Where(b => b.IsPrimary).Select(b => b.Id).Should().Equal(ids[2]);
        (await pharmacy.Owner.DeleteAsync($"{Medicines}/{medicine}/barcodes/{ids[2]}")).Status.Should().Be(204);
        (await BarcodesAsync(medicine)).Should().Equal((ids[0], true), (ids[1], false));
        (await pharmacy.AuditCountAsync("CATALOG.BARCODE_PRIMARY_CHANGED", medicine)).Should().Be(1);
        (await pharmacy.AuditCountAsync("CATALOG.BARCODE_REMOVED", medicine)).Should().Be(1);
        var entry = await pharmacy.ScalarAsync<Guid>("SELECT id FROM platform.audit_logs WHERE action = 'CATALOG.BARCODE_REMOVED' AND entity_id = @m", ("m", medicine));
        (await pharmacy.Owner.GetAsync($"/api/v1/audit/logs/{entry}"))["changes"].GetProperty("barcodes").GetProperty("before").GetArrayLength().Should().BePositive("the entry can be opened");

        (await pharmacy.Owner.DeleteAsync($"{Medicines}/{medicine}/barcodes/{ids[1]}")).Status.Should().Be(204);
        (await BarcodesAsync(medicine)).Should().Equal((ids[0], true));
        (await pharmacy.Owner.DeleteAsync($"{Medicines}/{medicine}/barcodes/{ids[0]}")).Status.Should().Be(204);
        (await BarcodesAsync(medicine)).Should().BeEmpty();
        (await pharmacy.Owner.DeleteAsync($"{Medicines}/{medicine}/barcodes/{ids[0]}")).Code.Should().Be("CATALOG.BARCODE_NOT_FOUND");
    }

    [Fact] // US-03-06-AC7, TS-03-046
    public async Task A_medicine_has_at_most_ten_barcodes()
    {
        var ten = Enumerable.Range(0, 10).Select(_ => new { code = Gtin(), format = "Gtin" }).ToList();
        var medicine = (await pharmacy.MedicineAsync(new { barcodes = ten })).Id;

        var eleventh = await AddAsync(medicine, Gtin());
        eleventh.Status.Should().Be(422);
        eleventh.Code.Should().Be("CATALOG.BARCODE_LIMIT_EXCEEDED");
    }

    [Fact] // US-03-06 validation rules: the create endpoint applies the same rules
    public async Task Barcodes_in_the_create_request_are_validated()
    {
        var gtin = Gtin();
        await pharmacy.MedicineAsync(new { barcodes = new[] { new { code = gtin, format = "Gtin" } } });
        async Task<ApiResponse> CreateAsync(params object[] barcodes) => await pharmacy.Owner.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new { barcodes }));

        (await CreateAsync(new { code = "5901234123458", format = "Gtin" })).FieldError("barcodes[0].code").Should().Be("CATALOG.BARCODE_INVALID_CHECKSUM");
        (await CreateAsync(new { code = "A1", format = "Internal" }, new { code = "a1", format = "Internal" })).FieldError("barcodes").Should().Be("CATALOG.BARCODE_DUPLICATE");
        (await CreateAsync(new { code = gtin, format = "Gtin" })).Code.Should().Be("CATALOG.BARCODE_DUPLICATE");
    }
}
