using FluentAssertions;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Barcodes that the pharmacy makes itself (US-03-17). Every test starts with a new sequence and the default prefix.</summary>
public sealed class CatalogGeneratedBarcodeTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await pharmacy.ExecuteAsync("DELETE FROM catalog.medicine_barcodes");
        await pharmacy.ExecuteAsync("DELETE FROM catalog.internal_barcode_counters");
        await pharmacy.ExecuteAsync("DELETE FROM org.organization_settings");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private Task<ApiResponse> GenerateAsync(Guid medicine, TestUser? user = null) => (user ?? pharmacy.Owner).PostAsync($"{Medicines}/{medicine}/barcodes/generate");

    private Task SetCounterAsync(long value)
        => pharmacy.ExecuteAsync("INSERT INTO catalog.internal_barcode_counters (organization_id, last_value) VALUES (@o, @v)", ("o", pharmacy.OrganizationId), ("v", value));

    private Task SetPrefixAsync(int value)
        => pharmacy.ExecuteAsync("INSERT INTO org.organization_settings (organization_id, key, value, updated_by) VALUES (@o, 'InternalBarcodePrefix', @v::jsonb, @u)",
            ("o", pharmacy.OrganizationId), ("v", value.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("u", pharmacy.OwnerId));

    private Task<long> StoredAsync(string what)
        => pharmacy.ScalarAsync<long>(what == "counter" ? "SELECT COALESCE((SELECT last_value FROM catalog.internal_barcode_counters), 0)" : "SELECT count(*) FROM catalog.medicine_barcodes");

    [Fact] // US-03-17-AC1, TS-03-090
    public async Task A_generated_barcode_has_the_prefix_the_next_number_and_a_check_digit()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;

        var first = await GenerateAsync(medicine);
        first.Status.Should().Be(201, first.Text);
        (first["code"].GetString(), first["format"].GetString(), first["source"].GetString(), first["isPrimary"].GetBoolean()).Should().Be(("2000000000015", "Internal", "Generated", true));
        (await pharmacy.AuditCountAsync("CATALOG.BARCODE_ADDED", medicine)).Should().Be(1);
        (await pharmacy.Owner.GetAsync($"{Medicines}/by-barcode/2000000000015")).Id.Should().Be(medicine);

        await SetPrefixAsync(29);
        var second = await GenerateAsync(medicine);
        (second["code"].GetString(), second["isPrimary"].GetBoolean()).Should().Be(("2900000000025", false), "the sequence goes on with a new prefix, and the first barcode stays the primary one");
    }

    [Fact] // US-03-17-AC2, TS-03-091
    public async Task Simultaneous_requests_get_different_codes()
    {
        var medicines = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            medicines.Add((await pharmacy.MedicineAsync()).Id);
        }

        var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => GenerateAsync(medicines[i % 4])));

        answers.Should().OnlyContain(a => a.Status == 201);
        answers.Select(a => a["code"].GetString()).Should().OnlyHaveUniqueItems();
        (await StoredAsync("counter")).Should().Be(20, "no number is lost");
    }

    [Fact] // US-03-17-AC2, BR-03-004: codes that somebody typed or imported before are left out
    public async Task A_code_that_was_typed_by_hand_is_skipped()
    {
        var (other, medicine) = ((await pharmacy.MedicineAsync()).Id, (await pharmacy.MedicineAsync()).Id);
        (await pharmacy.Owner.PostAsync($"{Medicines}/{other}/barcodes", new { code = "2000000000015", format = "Gtin" })).Status.Should().Be(201);
        (await pharmacy.Owner.PostAsync($"{Medicines}/{other}/barcodes", new { code = "2000000000022", format = "Internal" })).Status.Should().Be(201);

        (await GenerateAsync(medicine))["code"].GetString().Should().Be("2000000000039");
    }

    [Fact] // US-03-17-AC2: a code is typed at the moment in which it is generated
    public async Task A_code_typed_at_the_same_moment_belongs_to_one_medicine()
    {
        var (typed, generated) = ((await pharmacy.MedicineAsync()).Id, (await pharmacy.MedicineAsync()).Id);
        for (var i = 0; i < 5; i++)
        {
            var next = await pharmacy.ScalarAsync<long>("SELECT COALESCE((SELECT last_value FROM catalog.internal_barcode_counters), 0) + 1");
            var add = pharmacy.Owner.PostAsync($"{Medicines}/{typed}/barcodes", new { code = Pharmacy.Modules.Catalog.Domain.Barcode.Generated(20, next), format = "Internal" });
            var answers = await Task.WhenAll(add, GenerateAsync(generated));
            answers[0].Status.Should().BeOneOf(201, 409);
            answers[1].Status.Should().Be(201, answers[1].Text);
        }
    }

    [Fact] // US-03-17-AC3, TS-03-092
    public async Task The_end_of_the_sequence_a_wrong_prefix_and_a_full_medicine_are_refused()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        await SetCounterAsync(9_999_999_998);
        (await GenerateAsync(medicine))["code"].GetString().Should().Be("2099999999998");
        (await GenerateAsync(medicine)).Should().Match<ApiResponse>(a => a.Status == 409 && a.Code == "CATALOG.BARCODE_SEQUENCE_EXHAUSTED");
        (await StoredAsync("counter"), await StoredAsync("barcodes")).Should().Be((9_999_999_999, 1));

        // The settings refuse such a prefix; one that is there all the same makes no code.
        var settings = await pharmacy.Owner.GetAsync("/api/v1/settings/organization");
        (await pharmacy.Owner.PatchAsync("/api/v1/settings/organization", new { values = new Dictionary<string, int> { ["InternalBarcodePrefix"] = 30 } }, settings.ETag)).FieldError("InternalBarcodePrefix").Should().Be("SETTINGS.INVALID_VALUE");
        await SetPrefixAsync(19);
        (await GenerateAsync(medicine)).FieldError("InternalBarcodePrefix").Should().Be("COMMON.OUT_OF_RANGE");
        (await StoredAsync("barcodes")).Should().Be(1);
    }

    [Fact] // US-03-17-AC3, TS-03-092, VR-03-014
    public async Task A_medicine_has_at_most_ten_barcodes_also_with_simultaneous_requests()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => GenerateAsync(medicine)));
        answers.Count(a => a.Status == 201).Should().Be(10);
        answers.Where(a => a.Status != 201).Should().OnlyContain(a => a.Status == 422 && a.Code == "CATALOG.BARCODE_LIMIT_EXCEEDED");
        (await StoredAsync("counter")).Should().Be(10, "a refused request takes no number");
    }

    [Fact] // US-03-17-AC4, TS-03-093; ids of another pharmacy: OtherOrganizationTests
    public async Task Without_the_permission_or_for_an_unknown_medicine_no_code_is_taken()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        (await GenerateAsync(medicine, await pharmacy.UserAsync("CASHIER"))).Should().Match<ApiResponse>(a => a.Status == 403 && a.Code == "IDENTITY.PERMISSION_DENIED");
        (await GenerateAsync(Guid.NewGuid())).Should().Match<ApiResponse>(a => a.Status == 404 && a.Code == "CATALOG.MEDICINE_NOT_FOUND");
        (await StoredAsync("counter"), await StoredAsync("barcodes")).Should().Be((0, 0));
    }
}
