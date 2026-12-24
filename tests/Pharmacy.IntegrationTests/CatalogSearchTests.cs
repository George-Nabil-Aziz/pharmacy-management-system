using FluentAssertions;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Search (US-03-11). Every test uses names that do not resemble those of the others.</summary>
public sealed class CatalogSearchTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private async Task<List<Guid>> SearchAsync(string q, string query = "")
    {
        var response = await pharmacy.Owner.GetAsync($"{Medicines}/search?q={Uri.EscapeDataString(q)}{query}");
        response.Status.Should().Be(200, response.Text);
        return [.. response["items"].EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];
    }

    [Fact] // US-03-11-AC1, TS-03-066
    public async Task Every_supported_field_finds_the_medicine()
    {
        var ingredient = await pharmacy.IngredientAsync("Omeprazole", "اوميبرازول");
        var medicine = await pharmacy.MedicineAsync(new
        {
            code = "SRCH-1", tradeNameEn = "Gastrozak Forte", tradeNameAr = "جاستروزاك فورت", genericName = "Proton inhibitor",
            ingredients = new[] { new { activeIngredientId = ingredient, strengthValue = 20, strengthUnit = "mg" } }, barcodes = new[] { new { code = "4006381333931", format = "Gtin" } },
        });

        foreach (var q in new[] { "gastro", "FORTE", "جاستروزاك", "فورت", "proton", "omepra", "أوميبرازول", "srch-1", "4006381333931", " ٤٠٠٦٣٨١٣٣٣٩٣١ ", "gastrozka" })
        {
            (await SearchAsync(q)).Should().Contain(medicine.Id, $"'{q}' is searched");
        }

        (await pharmacy.Owner.PutAsync($"{ActiveIngredients}/{ingredient}", new { nameEn = "Esomeprazole" }, (await pharmacy.Owner.GetAsync($"{ActiveIngredients}/{ingredient}")).ETag)).Status.Should().Be(200);
        (await SearchAsync("esomep")).Should().Contain(medicine.Id, "a renamed ingredient is searchable at once (NFR-03-004)");

        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET status = 'Inactive' WHERE id = @id", ("id", medicine.Id));
        (await SearchAsync("gastrozak")).Should().NotContain(medicine.Id);
        (await SearchAsync("gastrozak", "&includeInactive=true")).Should().Contain(medicine.Id);
    }

    [Theory] // US-03-11-AC2, TS-03-067: stored in one spelling, searched in another
    [InlineData("أُوجمِنتين", "اوجمنتين")]
    [InlineData("مستشفى ة", "مستشفي ه")]
    [InlineData("كونجستال ٥٠٠", "كونجستال 500")]
    [InlineData("فلاجـــيل", "فلاجيل")]
    [InlineData("بروفين", "بروفيين")] // a typing error, found by similarity
    public async Task Arabic_spelling_variants_find_the_medicine(string stored, string typed)
    {
        var medicine = await pharmacy.MedicineAsync(new { tradeNameAr = stored });

        (await SearchAsync(typed)).Should().Contain(medicine.Id);
        (await SearchAsync(stored)).Should().Contain(medicine.Id);
    }

    [Fact] // US-03-11-AC2, SPEC-03 §13.2
    public async Task Results_are_ranked_by_tier_then_similarity_then_name()
    {
        async Task<Guid> AddAsync(string name, string? generic = null, string? code = null) => (await pharmacy.MedicineAsync(new { tradeNameEn = name, genericName = generic, code })).Id;
        var similar = await AddAsync("Voltarem");
        var generic = await AddAsync("Rofenac", generic: "voltaren diclofenac");
        var word = await AddAsync("Emulgel Voltaren");
        var longPrefix = await AddAsync("Voltarena Retard Suppositories");
        var prefixB = await AddAsync("Voltaren SR B");
        var prefixA = await AddAsync("Voltaren SR A");
        var exactName = await AddAsync("Voltaren");
        var code = await AddAsync("Zzz", code: "VOLTAREN");

        (await SearchAsync("voltaren")).Should().Equal(code, exactName, prefixA, prefixB, longPrefix, word, generic, similar);
        (await SearchAsync("voltaren", "&limit=2")).Should().Equal(code, exactName);
    }

    [Fact] // US-03-11-AC3, FR-03-023
    public async Task The_price_is_the_one_of_the_branch()
    {
        var medicine = await pharmacy.MedicineAsync(new { tradeNameEn = "Xarelto" });
        (await pharmacy.Owner.PutAsync($"/api/v1/branches/{pharmacy.BranchId}/catalog/medicines/{medicine.Id}/price", new { packPrice = 48, reason = "test" }, medicine.ETag)).Status.Should().Be(200);

        async Task<(decimal, decimal)> PriceAsync(string query)
        {
            var price = (await pharmacy.Owner.GetAsync($"{Medicines}/search?q=xarelto{query}"))["items"][0].GetProperty("price");
            return (price.GetProperty("packPrice").GetDecimal(), price.GetProperty("effectiveBaseUnitPrice").GetDecimal());
        }

        (await PriceAsync($"&branchId={pharmacy.BranchId}")).Should().Be((48m, 2m));
        (await PriceAsync($"&branchId={pharmacy.OtherBranchId}")).Should().Be((72m, 3m));
        (await PriceAsync("")).Should().Be((72m, 3m));
    }

    [Fact] // US-03-11 validation and edge cases, VR-03-024
    public async Task Queries_are_validated()
    {
        var one = await pharmacy.MedicineAsync(new { code = "7" });
        async Task<ApiResponse> GetAsync(string query) => await pharmacy.Owner.GetAsync($"{Medicines}/search?{query}");

        (await SearchAsync("7")).Should().Equal(one.Id);
        var tooShort = await GetAsync("q=a");
        tooShort.Status.Should().Be(422);
        tooShort.Code.Should().Be("CATALOG.SEARCH_QUERY_TOO_SHORT");
        (await GetAsync("q=")).FieldError("q").Should().Be("COMMON.REQUIRED");
        (await GetAsync("q=" + new string('a', 101))).FieldError("q").Should().Be("COMMON.MAX_LENGTH");
        (await GetAsync("q=abc&limit=51")).FieldError("limit").Should().Be("COMMON.OUT_OF_RANGE");
        (await SearchAsync("%%")).Should().BeEmpty("a percent sign is text, not a wildcard");
    }

    [Fact] // US-03-11-AC4, TS-03-069 (CS-07)
    public async Task A_branch_outside_the_scope_is_refused()
    {
        var cashier = await pharmacy.UserAsync("CASHIER");

        (await cashier.GetAsync($"{Medicines}/search?q=abc&branchId={pharmacy.BranchId}")).Status.Should().Be(200);
        (await cashier.GetAsync($"{Medicines}/search?q=abc&branchId={pharmacy.OtherBranchId}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await cashier.GetAsync($"{Medicines}/search?q=abc&branchId={Guid.NewGuid()}")).Code.Should().Be("ORG.BRANCH_NOT_FOUND");
    }
}
