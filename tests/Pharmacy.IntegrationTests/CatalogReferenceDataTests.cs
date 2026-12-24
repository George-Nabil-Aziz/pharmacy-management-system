using FluentAssertions;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>Manufacturers, active ingredients and dosage forms (US-03-01). Deactivated items on medicines are tested with the medicines.</summary>
public sealed class CatalogReferenceDataTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Manufacturers = "/api/v1/catalog/manufacturers";
    private const string Ingredients = "/api/v1/catalog/active-ingredients";
    private const string Forms = "/api/v1/catalog/dosage-forms";

    [Fact] // US-03-01-AC1, TS-03-001
    public async Task A_manufacturer_is_created_with_an_etag_and_can_be_updated()
    {
        var manager = await pharmacy.UserAsync("MANAGER");

        var created = await manager.PostAsync(Manufacturers, new { nameEn = "Pharco", nameAr = "فاركو", countryCode = "EG" });

        created.Status.Should().Be(201);
        created["isActive"].GetBoolean().Should().BeTrue();
        created["countryCode"].GetString().Should().Be("EG");
        created.ETag.Should().NotBeNullOrEmpty();

        var url = $"{Manufacturers}/{created.Id}";
        var updated = await manager.PutAsync(url, new { nameEn = "Pharco Pharmaceuticals", countryCode = "EG" }, created.ETag);
        updated.Status.Should().Be(200);
        updated.ETag.Should().NotBe(created.ETag);
        (await manager.GetAsync(url))["nameEn"].GetString().Should().Be("Pharco Pharmaceuticals");

        (await manager.PutAsync(url, new { nameEn = "X" }, created.ETag)).Status.Should().Be(412);
        (await manager.PutAsync(url, new { nameEn = "X" })).Status.Should().Be(428);
        (await manager.PutAsync($"{Manufacturers}/{Guid.NewGuid()}", new { nameEn = "X" }, created.ETag)).Code.Should().Be("CATALOG.REFERENCE_DATA_NOT_FOUND");
    }

    [Theory] // US-03-01-AC2, TS-03-002, edge case "Arabic name variants"
    [InlineData("Paracetamol", null, "  PARACETAMOL ", null)]
    [InlineData("Panadol A", "بنادول", "Panadol B", "بنادوْل")]
    public async Task A_name_equal_after_normalization_is_refused(string firstEn, string? firstAr, string secondEn, string? secondAr)
    {
        (await pharmacy.Owner.PostAsync(Ingredients, new { nameEn = firstEn, nameAr = firstAr })).Status.Should().Be(201);

        var second = await pharmacy.Owner.PostAsync(Ingredients, new { nameEn = secondEn, nameAr = secondAr });

        second.Status.Should().Be(409);
        second.Code.Should().Be("CATALOG.NAME_DUPLICATE");
    }

    [Fact]
    public async Task Simultaneous_creation_of_the_same_name_succeeds_once()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => pharmacy.Owner.PostAsync(Ingredients, new { nameEn = "Ibuprofen" })));

        results.Count(r => r.Status == 201).Should().Be(1);
        results.Count(r => r.Code == "CATALOG.NAME_DUPLICATE").Should().Be(4);
    }

    [Fact] // US-03-01-AC3, TS-03-003
    public async Task Provisioning_seeds_the_nineteen_dosage_forms()
    {
        var cashier = await pharmacy.UserAsync("CASHIER");

        var items = (await cashier.GetAsync(Forms))["items"].EnumerateArray().Where(f => f.GetProperty("isSeeded").GetBoolean()).ToList();

        items.Should().HaveCount(19);
        items.Should().OnlyContain(f => f.GetProperty("isActive").GetBoolean() && f.GetProperty("nameEn").GetString() != "" && f.GetProperty("nameAr").GetString() != "");

        // The seed script normalizes in SQL; it must agree with the application.
        foreach (var form in items)
        {
            var (en, ar) = (form.GetProperty("nameEn").GetString(), form.GetProperty("nameAr").GetString());
            (await pharmacy.ScalarAsync<string>("SELECT normalized_name_en || '|' || normalized_name_ar FROM catalog.dosage_forms WHERE id = @id", ("id", form.GetProperty("id").GetGuid())))
                .Should().Be($"{TextNormalizer.Normalize(en)}|{TextNormalizer.Normalize(ar)}");
        }
    }

    [Fact]
    public async Task A_dosage_form_code_is_validated_and_unique()
    {
        var invalid = await pharmacy.Owner.PostAsync(Forms, new { code = "TAB1", nameEn = "" });
        invalid.Status.Should().Be(400);
        invalid["errors"].GetProperty("code")[0].GetString().Should().Be("CATALOG.CODE_INVALID");
        invalid["errors"].GetProperty("nameEn")[0].GetString().Should().Be("COMMON.REQUIRED");

        (await pharmacy.Owner.PostAsync(Forms, new { code = "TABLET", nameEn = "Another tablet" })).Code.Should().Be("CATALOG.CODE_DUPLICATE");
        (await pharmacy.Owner.PostAsync(Manufacturers, new { nameEn = "Country", countryCode = "EGY" }))["errors"].GetProperty("countryCode")[0].GetString().Should().Be("CATALOG.COUNTRY_CODE_INVALID");
    }

    [Fact] // US-03-01 edge case: the name of a deactivated item can be used again, then the old item cannot come back
    public async Task Reactivating_an_item_whose_name_was_taken_is_refused()
    {
        var first = await pharmacy.Owner.PostAsync(Manufacturers, new { nameEn = "Eva" });
        (await pharmacy.Owner.PostAsync($"{Manufacturers}/{first.Id}/deactivate"))["isActive"].GetBoolean().Should().BeFalse();
        var second = await pharmacy.Owner.PostAsync(Manufacturers, new { nameEn = "EVA" });
        second.Status.Should().Be(201);

        (await pharmacy.Owner.PostAsync($"{Manufacturers}/{first.Id}/reactivate")).Code.Should().Be("CATALOG.NAME_DUPLICATE");

        (await pharmacy.Owner.DeleteAsync($"{Manufacturers}/{second.Id}")).Status.Should().Be(204);
        (await pharmacy.Owner.PostAsync($"{Manufacturers}/{first.Id}/reactivate"))["isActive"].GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task The_list_searches_normalized_names_filters_and_pages()
    {
        foreach (var name in new[] { "Zeta One 5%", "Zeta Two", "Zeta Three" })
        {
            (await pharmacy.Owner.PostAsync(Manufacturers, new { nameEn = name, nameAr = "زيتا " + name })).Status.Should().Be(201);
        }

        var page = await pharmacy.Owner.GetAsync($"{Manufacturers}?q=ZETA&pageSize=2");
        page["totalCount"].GetInt64().Should().Be(3);
        page["items"].GetArrayLength().Should().Be(2);
        (await pharmacy.Owner.GetAsync($"{Manufacturers}?q={Uri.EscapeDataString("زيتا")}"))["totalCount"].GetInt64().Should().Be(3);
        (await pharmacy.Owner.GetAsync($"{Manufacturers}?q={Uri.EscapeDataString("%")}"))["totalCount"].GetInt64().Should().Be(1, "a percent sign is text, not a wildcard");
        (await pharmacy.Owner.GetAsync($"{Manufacturers}?q=zeta&isActive=false"))["totalCount"].GetInt64().Should().Be(0);
        (await pharmacy.Owner.GetAsync($"{Manufacturers}?pageSize=101")).Status.Should().Be(400);
    }
}
