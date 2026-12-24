using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>Medicine search and barcode lookup at the POS (US-06-01, US-06-02). Permission and branch checks: AuthorizationTests.</summary>
public sealed class PosMedicineTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private string Url => $"/api/v1/branches/{pharmacy.BranchId}/pos/medicines";

    private async Task<string?[]> SearchAsync(TestUser user, string query)
        => [.. (await user.GetAsync($"{Url}/search?q={Uri.EscapeDataString(query)}"))["items"].EnumerateArray().Select(m => m.GetProperty("tradeNameEn").GetString())];

    [Fact] // US-06-01-AC1, AC2, TS-06-001, TS-06-002
    public async Task Search_ranks_barcode_before_name_before_ingredient()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var ingredient = await pharmacy.IngredientAsync("Panaquin");
        await pharmacy.MedicineAsync(new { tradeNameEn = "Adolix", ingredients = new[] { new { activeIngredientId = ingredient, strengthValue = 5, strengthUnit = "mg" } } });
        await pharmacy.MedicineAsync(new { tradeNameEn = "Panadol 500mg", barcodes = new[] { new { code = "PANA-500", format = "Internal" } } });
        await pharmacy.MedicineAsync(new { tradeNameEn = "Amoxil", tradeNameAr = "أموكسيسيلين" });

        (await SearchAsync(cashier, "pana")).Should().ContainInOrder("Panadol 500mg", "Adolix");
        (await SearchAsync(cashier, "pana-500"))[0].Should().Be("Panadol 500mg");
        (await SearchAsync(cashier, "اموكسي")).Should().Contain("Amoxil");
        (await SearchAsync(cashier, "أموكسي")).Should().Contain("Amoxil");
    }

    [Fact] // US-06-01-AC3 without stock, AC4, TS-06-004
    public async Task Search_shows_the_branch_price_and_no_costs_and_hides_inactive_medicines()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var medicine = await pharmacy.MedicineAsync(new { tradeNameEn = "Zyrtec", packSize = 10, prescriptionClass = "PrescriptionOnly", price = new { packPrice = 90 } });
        (await pharmacy.Owner.PutAsync($"/api/v1/branches/{pharmacy.BranchId}/catalog/medicines/{medicine.Id}/price", new { packPrice = 85.5, reason = "test" }, medicine.ETag)).Status.Should().Be(200);

        var found = (await cashier.GetAsync($"{Url}/search?q=zyrt"))["items"].EnumerateArray().Single();
        found.GetProperty("packPrice").GetDecimal().Should().Be(85.5m);
        found.GetProperty("baseUnitPrice").GetDecimal().Should().Be(8.55m);
        found.GetProperty("requiresPrescription").GetBoolean().Should().BeTrue();
        found.GetProperty("isControlled").GetBoolean().Should().BeFalse();
        found.TryGetProperty("lastPurchaseCost", out _).Should().BeFalse();

        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @m", ("m", medicine.Id));
        (await SearchAsync(cashier, "zyrt")).Should().BeEmpty();
    }

    [Theory] // VR-06-001, TS-06-004
    [InlineData("q=z", "q")]
    [InlineData("q=%20z%20", "q")]
    [InlineData("", "q")]
    [InlineData("q=zyrt&limit=21", "limit")]
    [InlineData("q=zyrt&limit=0", "limit")]
    public async Task Short_queries_and_wrong_limits_are_refused(string query, string field)
        => (await pharmacy.Owner.GetAsync($"{Url}/search?{query}")).FieldError(field).Should().NotBeNull();

    [Fact] // US-06-02-AC1 and AC3 (server side), TS-06-010
    public async Task A_barcode_finds_its_medicine_or_a_clear_error()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        var medicine = await pharmacy.MedicineAsync(new { barcodes = new[] { new { code = "4006381333931", format = "Gtin" } } });

        var found = await cashier.GetAsync($"{Url}/by-barcode/4006381333931");
        found.Status.Should().Be(200, found.Text);
        found.Id.Should().Be(medicine.Id);
        found["packPrice"].GetDecimal().Should().Be(72);
        found["taxRatePercent"].ValueKind.Should().Be(JsonValueKind.Number);

        var unknown = await cashier.GetAsync($"{Url}/by-barcode/9990001112223");
        (unknown.Status, unknown.Code).Should().Be((404, "SALES.BARCODE_NOT_FOUND"));
        (await cashier.GetAsync($"{Url}/by-barcode/123")).FieldError("code").Should().Be("SALES.BARCODE_INVALID");

        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @m", ("m", medicine.Id));
        var inactive = await cashier.GetAsync($"{Url}/by-barcode/4006381333931");
        (inactive.Status, inactive.Code).Should().Be((422, "SALES.MEDICINE_NOT_SELLABLE"));
    }
}
