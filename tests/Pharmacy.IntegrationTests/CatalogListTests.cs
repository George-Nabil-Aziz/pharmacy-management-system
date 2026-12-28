using FluentAssertions;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Medicine list and details (US-03-12).</summary>
public sealed class CatalogListTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private async Task<List<string?>> NamesAsync(string query)
    {
        var response = await pharmacy.Owner.GetAsync($"{Medicines}?{query}");
        response.Status.Should().Be(200, response.Text);
        return [.. response["items"].EnumerateArray().Select(i => i.GetProperty("tradeNameEn").GetString())];
    }

    [Fact] // US-03-12-AC1, US-03-02-AC6, TS-03-013, TS-03-070
    public async Task The_list_filters_sorts_and_pages()
    {
        var root = await pharmacy.CategoryAsync();
        var child = await pharmacy.CategoryAsync(parentId: root);
        var grandchild = await pharmacy.CategoryAsync(parentId: child);
        var maker = (await pharmacy.Owner.PostAsync(Manufacturers, new { nameEn = Unique("Maker") })).Id;
        var ingredient = await pharmacy.IngredientAsync();
        var tax = (await pharmacy.Owner.PostAsync("/api/v1/catalog/tax-categories", new { code = "LIST", nameEn = "List", ratePercent = 5 })).Id;
        await pharmacy.MedicineAsync(new { tradeNameEn = "A", categoryId = root, manufacturerId = maker, prescriptionClass = "OTC" });
        await pharmacy.MedicineAsync(new { tradeNameEn = "B", categoryId = child, dosageFormId = await pharmacy.DosageFormAsync("SYRUP"), storageCondition = "Frozen", taxCategoryId = tax });
        await pharmacy.MedicineAsync(new
        {
            tradeNameEn = "C", categoryId = grandchild, barcodes = new[] { new { code = "LIST-1", format = "Internal" } },
            ingredients = new[] { new { activeIngredientId = ingredient, strengthValue = 1, strengthUnit = "g" } },
        });
        await pharmacy.MedicineAsync(new { tradeNameEn = "D" });
        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE category_id = @c", ("c", child));

        (await NamesAsync($"categoryId={root}")).Should().Equal("A", "B", "C");
        (await NamesAsync($"categoryId={root}&status=Inactive")).Should().Equal("B");
        (await NamesAsync($"categoryId={root}&manufacturerId={maker}")).Should().Equal("A");
        (await NamesAsync($"categoryId={root}&dosageFormId={await pharmacy.DosageFormAsync("SYRUP")}")).Should().Equal("B");
        (await NamesAsync($"categoryId={root}&prescriptionClass=OTC")).Should().Equal("A");
        (await NamesAsync($"categoryId={root}&storageCondition=Frozen")).Should().Equal("B");
        (await NamesAsync($"taxCategoryId={tax}")).Should().Equal("B");
        (await NamesAsync($"activeIngredientId={ingredient}")).Should().Equal("C");
        (await NamesAsync($"categoryId={root}&hasBarcode=true")).Should().Equal("C");
        (await NamesAsync($"categoryId={root}&hasBarcode=false")).Should().Equal("A", "B");
        (await NamesAsync($"categoryId={root}&sort=-tradeNameEn")).Should().Equal("C", "B", "A");
        (await NamesAsync($"categoryId={root}&sort=tradeNameAr,-code")).Should().Equal("C", "B", "A");
        (await NamesAsync($"categoryId={root}&sort=-createdAt")).Should().Equal("C", "B", "A");

        var page = await pharmacy.Owner.GetAsync($"{Medicines}?categoryId={root}&page=2&pageSize=2");
        (page["totalCount"].GetInt64(), page["page"].GetInt32(), page["pageSize"].GetInt32(), page["items"].GetArrayLength()).Should().Be((3, 2, 2, 1));

        (await pharmacy.Owner.GetAsync($"{Medicines}?sort=price")).FieldError("sort").Should().Be("COMMON.INVALID_ENUM");
        (await pharmacy.Owner.GetAsync($"{Medicines}?status=Old")).FieldError("status").Should().Be("COMMON.INVALID_ENUM");
        (await pharmacy.Owner.GetAsync($"{Medicines}?pageSize=101")).Status.Should().Be(400);
        (await pharmacy.Owner.GetAsync($"{Medicines}?categoryId=x")).Code.Should().Be("COMMON.VALIDATION_FAILED");
    }

    [Fact] // US-03-12-AC3, TS-03-072
    public async Task Cost_fields_exist_only_for_users_who_may_see_costs()
    {
        var medicine = await pharmacy.MedicineAsync();
        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET last_purchase_cost = 2.5, last_purchase_cost_at = now() WHERE id = @id", ("id", medicine.Id));

        var owner = await pharmacy.Owner.GetAsync($"{Medicines}/{medicine.Id}");
        owner["lastPurchaseCost"].GetDecimal().Should().Be(2.5m);
        owner.Body.TryGetProperty("lastPurchaseCostAt", out _).Should().BeTrue();

        foreach (var role in new[] { "MANAGER", "INVENTORY", "ACCOUNTANT" })
        {
            (await (await pharmacy.UserAsync(role)).GetAsync($"{Medicines}/{medicine.Id}"))["lastPurchaseCost"].GetDecimal().Should().Be(2.5m, role);
        }

        var cashier = await (await pharmacy.UserAsync("CASHIER")).GetAsync($"{Medicines}/{medicine.Id}");
        cashier.Status.Should().Be(200);
        cashier.Text.Should().NotContain("lastPurchaseCost");
    }
}
