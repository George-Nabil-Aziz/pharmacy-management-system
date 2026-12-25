using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>Tax categories (US-03-03).</summary>
public sealed class CatalogTaxCategoryTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/catalog/tax-categories";

    [Fact] // US-06-05-AC3
    public async Task A_new_rate_applies_to_new_quotes_and_not_to_a_completed_sale()
    {
        var tax = await pharmacy.TaxAsync(14);
        var medicine = await pharmacy.InStockAsync(100, packPrice: 11.4m, taxCategoryId: tax);
        var drawer = await pharmacy.DrawerAsync();
        var sale = await drawer.SoldAsync(11.4m, SaleData.Line(medicine));
        var before = await pharmacy.Owner.GetAsync($"{Url}/{tax}");
        var changed = await pharmacy.Owner.PutAsync($"{Url}/{tax}", new { code = before["code"].GetString(), nameEn = before["nameEn"].GetString(), ratePercent = 10 }, before.ETag);
        changed.Status.Should().Be(200, changed.Text);

        var line = (await drawer.User.GetAsync(pharmacy.Url($"/{sale.Id}")))["lines"][0];
        (line.GetProperty("taxRatePercent").GetDecimal(), line.GetProperty("taxAmount").GetDecimal()).Should().Be((14m, 1.4m));
        var quote = await drawer.User.PostAsync($"/api/v1/branches/{pharmacy.BranchId}/pos/quote", new { lines = new[] { SaleData.Line(medicine) } });
        quote.Status.Should().Be(200, quote.Text);
        quote["lines"][0].GetProperty("taxRatePercent").GetDecimal().Should().Be(10);
    }

    [Fact] // US-06-05-AC4: the sale has no code for it, because no medicine can be without one
    public async Task A_medicine_cannot_be_without_a_tax_category()
    {
        var medicine = await pharmacy.InStockAsync(0);
        var remove = () => pharmacy.ExecuteAsync("UPDATE catalog.medicines SET tax_category_id = NULL WHERE id = @m", ("m", medicine));
        (await remove.Should().ThrowAsync<Npgsql.PostgresException>()).Which.SqlState.Should().Be(Npgsql.PostgresErrorCodes.NotNullViolation);
    }

    private Task<ApiResponse> CreateAsync(string code, object rate) => pharmacy.Owner.PostAsync(Url, new { code, nameEn = $"Tax {code}", nameAr = "ضريبة", ratePercent = rate });

    [Fact] // US-03-03-AC1, AC2, TS-03-015, TS-03-016
    public async Task Creation_and_rate_changes_are_audited()
    {
        var created = await CreateAsync("STD14", 14.00m);
        created.Status.Should().Be(201);
        created["isActive"].GetBoolean().Should().BeTrue();
        (await pharmacy.AuditCountAsync("CATALOG.TAX_CATEGORY_CREATED", created.Id)).Should().Be(1);

        var changed = await pharmacy.Owner.PutAsync($"{Url}/{created.Id}", new { code = "STD14", nameEn = "Standard", ratePercent = 10.00m }, created.ETag);
        changed.Status.Should().Be(200);
        changed.ETag.Should().NotBe(created.ETag);
        (await pharmacy.Owner.GetAsync($"{Url}/{created.Id}"))["ratePercent"].GetDecimal().Should().Be(10.00m);
        (await pharmacy.ScalarAsync<string>("SELECT (before_json->>'ratePercent') || '>' || (after_json->>'ratePercent') FROM platform.audit_logs WHERE action = 'CATALOG.TAX_CATEGORY_UPDATED' AND entity_id = @id", ("id", created.Id)))
            .Should().Be("14.00>10.00");

        (await pharmacy.Owner.PutAsync($"{Url}/{created.Id}", new { code = "STD14", nameEn = "Standard", ratePercent = 5 }, created.ETag)).Status.Should().Be(412);
        (await CreateAsync("STD14", 1)).Code.Should().Be("CATALOG.CODE_DUPLICATE");
    }

    [Theory] // US-03-03-AC4, TS-03-018
    [InlineData(100.01, false)]
    [InlineData(5.555, false)]
    [InlineData(-0.01, false)]
    [InlineData(0.00, true)]
    [InlineData(100.00, true)]
    public async Task The_rate_is_a_percentage_with_two_decimals(double rate, bool valid)
    {
        var response = await CreateAsync(rate == 0 ? "ZERO" : "FULL", rate);

        response.Status.Should().Be(valid ? 201 : 400);
        if (!valid)
        {
            response["errors"].GetProperty("ratePercent")[0].GetString().Should().Be("COMMON.OUT_OF_RANGE");
        }
    }

    [Fact] // US-03-03-AC3, AC5, TS-03-017, TS-03-019
    public async Task There_is_always_one_active_default()
    {
        var seeded = (await pharmacy.Owner.GetAsync(Url))["items"].EnumerateArray().Single(c => c.GetProperty("code").GetString() == "DEFAULT");
        seeded.GetProperty("isDefault").GetBoolean().Should().BeTrue();
        seeded.GetProperty("requiresReview").GetBoolean().Should().BeTrue();
        seeded.GetProperty("ratePercent").GetDecimal().Should().Be(0);
        var seededId = seeded.GetProperty("id").GetGuid();
        (await pharmacy.Owner.PostAsync($"{Url}/{seededId}/deactivate")).Code.Should().Be("CATALOG.TAX_CATEGORY_IS_DEFAULT");

        var (std, old) = (await CreateAsync("NEWDEF", 14), await CreateAsync("OLD5", 5));
        (await pharmacy.Owner.PostAsync($"{Url}/{old.Id}/deactivate"))["isActive"].GetBoolean().Should().BeFalse();
        (await pharmacy.AuditCountAsync("CATALOG.TAX_CATEGORY_DEACTIVATED", old.Id)).Should().Be(1);
        (await pharmacy.Owner.PostAsync($"{Url}/{std.Id}/set-default"))["isDefault"].GetBoolean().Should().BeTrue();
        (await pharmacy.AuditCountAsync("CATALOG.TAX_CATEGORY_SET_DEFAULT", std.Id)).Should().Be(1);

        var inactive = await pharmacy.Owner.PostAsync($"{Url}/{old.Id}/set-default");
        inactive.Status.Should().Be(422);
        inactive.Code.Should().Be("CATALOG.REFERENCE_DATA_INACTIVE");
        (await pharmacy.Owner.GetAsync($"{Url}/{std.Id}"))["isDefault"].GetBoolean().Should().BeTrue();

        var race = await Task.WhenAll(new[] { seededId, std.Id, seededId, std.Id }.Select(id => pharmacy.Owner.PostAsync($"{Url}/{id}/set-default")));
        race.Should().OnlyContain(r => r.Status == 200);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM catalog.tax_categories WHERE is_default")).Should().Be(1);
    }

    [Fact] // US-03-03-AC6, TS-03-020
    public async Task A_manager_reads_but_does_not_change_tax_categories()
    {
        var manager = await pharmacy.UserAsync("MANAGER");
        (await manager.GetAsync(Url)).Status.Should().Be(200);
        (await manager.PostAsync(Url, new { code = "MGR", nameEn = "x", ratePercent = 1 })).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await pharmacy.Owner.GetAsync($"{Url}/{Guid.NewGuid()}")).Code.Should().Be("CATALOG.REFERENCE_DATA_NOT_FOUND");
    }
}
