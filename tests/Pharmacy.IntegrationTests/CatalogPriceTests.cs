using System.Text.Json;
using FluentAssertions;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Organization price, branch overrides and history (US-03-07, US-03-08).</summary>
public sealed class CatalogPriceTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private string BranchUrl(Guid medicine, Guid? branch = null) => $"/api/v1/branches/{branch ?? pharmacy.BranchId}/catalog/medicines/{medicine}";

    private async Task<(decimal Pack, decimal? Unit)> EffectiveAsync(Guid medicine, Guid branch)
    {
        var response = await pharmacy.Owner.GetAsync(BranchUrl(medicine, branch) + "/effective");
        response.Status.Should().Be(200, response.Text);
        return (response["packPrice"].GetDecimal(), response["baseUnitPrice"].ValueKind == JsonValueKind.Null ? null : response["baseUnitPrice"].GetDecimal());
    }

    private async Task<List<JsonElement>> HistoryAsync(Guid medicine, TestUser? user = null, string query = "")
        => [.. (await (user ?? pharmacy.Owner).GetAsync($"{Medicines}/{medicine}/price-history{query}"))["items"].EnumerateArray()];

    [Fact] // US-03-07-AC1, AC2, TS-03-050, TS-03-051
    public async Task The_organization_price_changes_with_history_audit_and_confirmation()
    {
        var medicine = await pharmacy.MedicineAsync(); // 72.00
        var url = $"{Medicines}/{medicine.Id}/price";

        var large = await pharmacy.Owner.PutAsync(url, new { packPrice = 100, reason = "New list" }, medicine.ETag);
        large.Status.Should().Be(422);
        large.Code.Should().Be("CATALOG.PRICE_CHANGE_CONFIRMATION_REQUIRED");
        (await pharmacy.Owner.PutAsync(url, new { packPrice = 80, reason = "New list" }, "\"1\"")).Status.Should().Be(412);
        (await pharmacy.Owner.PutAsync(url, new { packPrice = 80, reason = "New list" })).Status.Should().Be(428);
        (await HistoryAsync(medicine.Id)).Should().HaveCount(1, "refused changes leave no trace");

        var small = await pharmacy.Owner.PutAsync(url, new { packPrice = 80, baseUnitPrice = 4, reason = "New list" }, medicine.ETag);
        small.Status.Should().Be(200, small.Text);
        small.ETag.Should().NotBe(medicine.ETag);
        var confirmed = await pharmacy.Owner.PutAsync(url, new { packPrice = 200, reason = "Shortage", confirmLargeChange = true }, small.ETag);
        confirmed["price"].GetProperty("packPrice").GetDecimal().Should().Be(200);

        var history = await HistoryAsync(medicine.Id);
        history.Select(h => h.GetProperty("newPackPrice").GetDecimal()).Should().Equal(200, 80, 72);
        history.Select(h => h.GetProperty("changeType").GetString()).Should().Equal("Change", "Change", "Initial");
        history[0].GetProperty("oldPackPrice").GetDecimal().Should().Be(80);
        history[0].GetProperty("oldBaseUnitPrice").GetDecimal().Should().Be(4);
        history[0].GetProperty("reason").GetString().Should().Be("Shortage");
        history[0].GetProperty("changedBy").GetGuid().Should().Be(pharmacy.OwnerId);
        (await pharmacy.AuditCountAsync("CATALOG.PRICE_CHANGED", medicine.Id)).Should().Be(2);
    }

    [Fact] // US-03-07-AC3, TS-03-052
    public async Task The_organization_price_needs_organization_wide_scope()
    {
        var medicine = await pharmacy.MedicineAsync();
        var branchManager = await pharmacy.UserAsync("MANAGER");
        var generalManager = await pharmacy.UserAsync("MANAGER", allBranches: true);

        var denied = await branchManager.PutAsync($"{Medicines}/{medicine.Id}/price", new { packPrice = 75, reason = "test" }, medicine.ETag);
        denied.Status.Should().Be(403);
        denied.Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await generalManager.PutAsync($"{Medicines}/{medicine.Id}/price", new { packPrice = 75, reason = "test" }, medicine.ETag)).Status.Should().Be(200);
    }

    [Fact] // VR-03-016 … VR-03-018, US-03-07 error scenarios
    public async Task Prices_and_reasons_are_validated()
    {
        var whole = await pharmacy.MedicineAsync(new { allowSplitPack = false });
        var response = await pharmacy.Owner.PutAsync($"{Medicines}/{whole.Id}/price", new { packPrice = 0, baseUnitPrice = 1, reason = " " }, whole.ETag);

        (response.FieldError("packPrice"), response.FieldError("baseUnitPrice"), response.FieldError("reason")).Should().Be(("CATALOG.PRICE_INVALID", "CATALOG.PRICE_INVALID", "COMMON.REQUIRED"));
        (await pharmacy.Owner.GetAsync($"{Medicines}/{Guid.NewGuid()}/price-history")).Code.Should().Be("CATALOG.MEDICINE_NOT_FOUND");
    }

    [Fact] // BR-03-009
    public async Task The_history_cannot_be_changed_or_deleted()
    {
        var medicine = await pharmacy.MedicineAsync();
        foreach (var sql in new[] { "UPDATE catalog.medicine_price_history SET reason = 'x' WHERE medicine_id = @m", "DELETE FROM catalog.medicine_price_history WHERE medicine_id = @m" })
        {
            await FluentActions.Awaiting(() => pharmacy.ExecuteAsync(sql, ("m", medicine.Id))).Should().ThrowAsync<Npgsql.PostgresException>().WithMessage("*append-only*");
        }
    }

    [Fact] // US-03-08-AC1, AC2, TS-03-054, TS-03-055
    public async Task A_branch_override_affects_only_its_branch_until_it_is_removed()
    {
        var manager = await pharmacy.UserAsync("MANAGER");
        var medicine = await pharmacy.MedicineAsync(new { price = new { packPrice = 72, baseUnitPrice = 3.5 } });

        (await manager.PutAsync(BranchUrl(medicine.Id) + "/price", new { packPrice = 60, reason = "Local offer" })).Status.Should().Be(428);
        var set = await manager.PutAsync(BranchUrl(medicine.Id) + "/price", new { packPrice = 60, reason = "Local offer" }, medicine.ETag);
        set.Status.Should().Be(200, set.Text);
        set["branchPrices"][0].GetProperty("packPrice").GetDecimal().Should().Be(60);
        (await EffectiveAsync(medicine.Id, pharmacy.BranchId)).Should().Be((60m, 2.5m), "the unit price comes from the pack price of the override");
        (await EffectiveAsync(medicine.Id, pharmacy.OtherBranchId)).Should().Be((72m, 3.5m));

        (await manager.SendAsync(HttpMethod.Delete, BranchUrl(medicine.Id) + "/price", new { reason = "x" })).FieldError("reason").Should().Be("COMMON.REQUIRED");
        (await manager.SendAsync(HttpMethod.Delete, BranchUrl(medicine.Id) + "/price", new { reason = "Offer ended" })).Status.Should().Be(204);
        (await EffectiveAsync(medicine.Id, pharmacy.BranchId)).Should().Be((72m, 3.5m));

        var history = await HistoryAsync(medicine.Id, query: $"?scope={pharmacy.BranchId}");
        history.Select(h => h.GetProperty("changeType").GetString()).Should().Equal("OverrideRemoved", "OverrideSet");
        history[0].GetProperty("oldPackPrice").GetDecimal().Should().Be(60);
        (await pharmacy.AuditCountAsync("CATALOG.PRICE_CHANGED", medicine.Id)).Should().Be(2);

        (await manager.SendAsync(HttpMethod.Delete, BranchUrl(medicine.Id) + "/price", new { reason = "Again" })).Status.Should().Be(204);
        (await HistoryAsync(medicine.Id)).Should().HaveCount(3, "removing nothing changes nothing");
    }

    [Fact] // US-03-08-AC3, US-03-12-AC2 (branch prices of the own branches only), TS-03-056, FR-03-021, FR-03-031
    public async Task Prices_of_other_branches_are_neither_changed_nor_shown()
    {
        var manager = await pharmacy.UserAsync("MANAGER");
        var medicine = await pharmacy.MedicineAsync();
        (await manager.PutAsync(BranchUrl(medicine.Id, pharmacy.OtherBranchId) + "/price", new { packPrice = 60, reason = "test" }, medicine.ETag)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await pharmacy.Owner.PutAsync(BranchUrl(medicine.Id, pharmacy.OtherBranchId) + "/price", new { packPrice = 60, reason = "test" }, medicine.ETag)).Status.Should().Be(200);

        (await manager.GetAsync($"{Medicines}/{medicine.Id}"))["branchPrices"].GetArrayLength().Should().Be(0);
        (await HistoryAsync(medicine.Id, manager)).Should().HaveCount(1);
        (await HistoryAsync(medicine.Id)).Should().HaveCount(2);
        (await HistoryAsync(medicine.Id, query: "?scope=Organization")).Should().HaveCount(1);
        (await manager.GetAsync($"{Medicines}/{medicine.Id}/price-history?scope={pharmacy.OtherBranchId}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await manager.GetAsync($"{Medicines}/{medicine.Id}/price-history?scope={Guid.NewGuid()}")).Code.Should().Be("ORG.BRANCH_NOT_FOUND");
        (await manager.GetAsync($"{Medicines}/{medicine.Id}/price-history?scope=x")).Status.Should().Be(400);
    }

    [Fact] // SPEC-03 §13.3: also overrides of a branch the user cannot see
    public async Task Disabling_split_packs_clears_the_unit_prices_of_every_branch()
    {
        var medicine = await pharmacy.MedicineAsync();
        var set = await pharmacy.Owner.PutAsync(BranchUrl(medicine.Id, pharmacy.OtherBranchId) + "/price", new { packPrice = 60, baseUnitPrice = 3, reason = "test" }, medicine.ETag);
        var manager = await pharmacy.UserAsync("MANAGER");

        (await manager.PutAsync($"{Medicines}/{medicine.Id}", set.UpdateRequest(new { allowSplitPack = false }), set.ETag)).Status.Should().Be(200);

        (await EffectiveAsync(medicine.Id, pharmacy.OtherBranchId)).Should().Be((60m, null));
        (await HistoryAsync(medicine.Id, query: $"?scope={pharmacy.OtherBranchId}"))[0].GetProperty("reason").GetString().Should().Be("Split pack disabled");
    }
}

/// <summary>Settings are shared by the organization, so this runs in its own pharmacy.</summary>
public sealed class CatalogPriceSettingsTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    [Fact] // US-03-08-AC3, TS-03-056, FR-03-020
    public async Task The_settings_turn_overrides_off_and_move_the_confirmation_threshold()
    {
        foreach (var (key, value) in new[] { ("AllowBranchPriceOverride", "false"), ("PriceChangeConfirmThresholdPercent", "50") })
        {
            await pharmacy.ExecuteAsync("INSERT INTO org.organization_settings (organization_id, key, value, updated_by) VALUES (@o, @k, @v::jsonb, @u)", ("o", pharmacy.OrganizationId), ("k", key), ("v", value), ("u", pharmacy.OwnerId));
        }

        var medicine = await pharmacy.MedicineAsync(); // 72.00
        var url = $"/api/v1/branches/{pharmacy.BranchId}/catalog/medicines/{medicine.Id}/price";
        var refused = await pharmacy.Owner.PutAsync(url, new { packPrice = 60, reason = "test" }, medicine.ETag);
        refused.Status.Should().Be(409);
        refused.Code.Should().Be("CATALOG.BRANCH_PRICE_OVERRIDE_DISABLED");
        (await pharmacy.Owner.PutAsync($"{Medicines}/{medicine.Id}/price", new { packPrice = 108, reason = "test" }, medicine.ETag)).Status.Should().Be(200, "50% is not above the threshold");
    }
}
