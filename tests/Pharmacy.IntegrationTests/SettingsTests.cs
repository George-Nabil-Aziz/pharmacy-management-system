using System.Data.Common;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Organization.Infrastructure.Settings;

namespace Pharmacy.IntegrationTests;

/// <summary>US-10-17, US-10-18, US-10-19, US-02-05-AC5, US-02-07.</summary>
public sealed class SettingsTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>, IAsyncLifetime
{
    private const string Organization = "/api/v1/settings/organization";

    private string Branch => $"/api/v1/branches/{pharmacy.BranchId}/settings";

    private ISettingsReader Reader => pharmacy.Factory.Services.GetRequiredService<ISettingsReader>();

    public async Task InitializeAsync() // every test starts from the defaults
    {
        await pharmacy.ExecuteAsync("DELETE FROM org.branch_settings");
        await pharmacy.ExecuteAsync("DELETE FROM org.organization_settings");
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static object Values(params (string Key, object? Value)[] values) => new { values = values.ToDictionary(v => v.Key, v => v.Value) };

    private static JsonElement Item(ApiResponse view, string key) => view["items"].EnumerateArray().Single(i => i.GetProperty("key").GetString() == key);

    /// <summary>Sends a change with the current ETag.</summary>
    private static async Task<ApiResponse> PatchAsync(TestUser user, string url, params (string Key, object? Value)[] values)
        => await user.PatchAsync(url, Values(values), (await user.GetAsync(url)).ETag);

    private Task<T> ReadAsync<T>(Setting<T> setting, Guid? branch) => Reader.GetAsync(setting, pharmacy.OrganizationId, branch, CancellationToken.None);

    [Fact] // US-02-07-AC1, TS-02-037
    public async Task A_new_branch_has_the_documented_defaults()
    {
        var view = await pharmacy.Owner.GetAsync(Branch);

        view.Status.Should().Be(200);
        view.ETag.Should().NotBeNull();
        Item(view, "NearExpiryThresholdDays").GetProperty("value").GetInt32().Should().Be(90);
        Item(view, "DoNotSellWindowDays").GetProperty("value").GetInt32().Should().Be(0);
        Item(view, "AdjustmentApprovalThresholdAmount").GetProperty("value").GetString().Should().Be("1000.00");
        Item(view, "ReceiptFooterAr").GetProperty("value").GetString().Should().BeEmpty();
        Item(view, "ReceiptFooterEn").GetProperty("value").GetString().Should().BeEmpty();
        Item(view, "DefaultTaxCategoryId").GetProperty("value").ValueKind.Should().Be(JsonValueKind.Null);
        Item(view, "PricesIncludeTax").GetProperty("value").GetBoolean().Should().BeTrue();
        Item(view, "PricesIncludeTax").GetProperty("overridable").GetBoolean().Should().BeFalse();
        Item(view, "TransfersOutEnabled").GetProperty("value").GetBoolean().Should().BeTrue();
        Item(view, "TransfersInEnabled").GetProperty("value").GetBoolean().Should().BeTrue();
        view["items"].EnumerateArray().Should().OnlyContain(i => i.GetProperty("source").GetString() == "Default");
    }

    [Fact] // FR-10-038, FR-10-042, US-10-18-AC1, US-10-19-AC1, TS-10-090, TS-10-094
    public async Task The_branch_value_wins_over_the_organization_value_and_can_be_removed()
    {
        (await PatchAsync(pharmacy.Owner, Organization, ("NearExpiryThresholdDays", 100))).Status.Should().Be(200);
        var inherited = Item(await pharmacy.Owner.GetAsync(Branch), "NearExpiryThresholdDays");
        inherited.GetProperty("value").GetInt32().Should().Be(100);
        inherited.GetProperty("source").GetString().Should().Be("Organization");

        var changed = await PatchAsync(pharmacy.Owner, Branch, ("NearExpiryThresholdDays", 60));
        var own = Item(changed, "NearExpiryThresholdDays");
        own.GetProperty("value").GetInt32().Should().Be(60);
        own.GetProperty("source").GetString().Should().Be("Branch");
        own.GetProperty("inheritedValue").GetInt32().Should().Be(100);
        (await ReadAsync(PharmacySettings.NearExpiryThresholdDays, pharmacy.BranchId)).Should().Be(60);
        (await ReadAsync(PharmacySettings.NearExpiryThresholdDays, pharmacy.OtherBranchId)).Should().Be(100);
        (await ReadAsync(PharmacySettings.NearExpiryThresholdDays, null)).Should().Be(100);

        (await pharmacy.Owner.DeleteAsync($"{Branch}/NearExpiryThresholdDays")).Status.Should().Be(204);
        (await pharmacy.Owner.DeleteAsync($"{Branch}/NearExpiryThresholdDays")).Status.Should().Be(204, "removing is repeatable");
        (await ReadAsync(PharmacySettings.NearExpiryThresholdDays, pharmacy.BranchId)).Should().Be(100);
        (await pharmacy.Owner.DeleteAsync($"{Branch}/Currency")).Status.Should().Be(400);
    }

    [Fact] // US-02-07-AC2, US-02-05-AC5, FR-10-039, TS-02-028, TS-02-038
    public async Task A_change_is_audited_with_the_old_and_new_value()
    {
        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        (await PatchAsync(manager, Branch, ("NearExpiryThresholdDays", 120))).Status.Should().Be(200);
        (await PatchAsync(pharmacy.Owner, Organization, ("DefaultLanguage", "en"))).Status.Should().Be(200);

        (await ReadAsync(PharmacySettings.NearExpiryThresholdDays, pharmacy.BranchId)).Should().Be(120);
        const string Sql = "SELECT (before_json ->> @k) || '>' || (after_json ->> @k) FROM platform.audit_logs WHERE action = @a AND entity_id = @e AND after_json ? @k ORDER BY occurred_at DESC LIMIT 1";
        (await pharmacy.ScalarAsync<string>(Sql, ("a", "SETTINGS.BRANCH_SETTING_CHANGED"), ("e", pharmacy.BranchId), ("k", "NearExpiryThresholdDays"))).Should().Be("90>120");
        (await pharmacy.ScalarAsync<string>(Sql, ("a", "SETTINGS.ORGANIZATION_SETTING_CHANGED"), ("e", pharmacy.OrganizationId), ("k", "DefaultLanguage"))).Should().Be("ar>en");
    }

    [Theory] // US-10-18-AC2, US-10-19-AC2, US-02-07-AC3, TS-10-091, TS-10-095, TS-02-039
    [InlineData(false, "ReturnWindowDays", "\"thirty\"", "SETTINGS.INVALID_VALUE")]
    [InlineData(false, "ReturnWindowDays", "400", "SETTINGS.INVALID_VALUE")]
    [InlineData(false, "ReturnWindowDays", "1.5", "SETTINGS.INVALID_VALUE")]
    [InlineData(false, "DefaultLanguage", "\"fr\"", "SETTINGS.INVALID_VALUE")]
    [InlineData(false, "Currency", "\"USD\"", "SETTINGS.INVALID_VALUE")]
    [InlineData(false, "EnforcePrescriptionForRxOnly", "\"yes\"", "SETTINGS.INVALID_VALUE")]
    [InlineData(false, "RoleDiscountLimits", "{\"CASHIER\":5}", "SETTINGS.INVALID_VALUE")] // every role is needed
    [InlineData(false, "RoleDiscountLimits", "{\"OWNER\":101,\"MANAGER\":20,\"PHARMACIST\":10,\"CASHIER\":5,\"ACCOUNTANT\":0,\"INVENTORY\":0}", "SETTINGS.INVALID_VALUE")]
    [InlineData(false, "NoSuchSetting", "1", "SETTINGS.UNKNOWN_KEY")]
    [InlineData(false, "CashVarianceTolerance", "\"5.00\"", "SETTINGS.READ_ONLY")] // exists per branch only
    [InlineData(true, "PricesIncludeTax", "false", "SETTINGS.NOT_OVERRIDABLE")]
    [InlineData(true, "NearExpiryThresholdDays", "0", "SETTINGS.INVALID_VALUE")]
    [InlineData(true, "DoNotSellWindowDays", "100", "ORG.SETTING_CONFLICT")] // above the near-expiry threshold of 90
    [InlineData(true, "AdjustmentApprovalThresholdAmount", "\"-1\"", "SETTINGS.INVALID_VALUE")]
    [InlineData(true, "AdjustmentApprovalThresholdAmount", "1000.00", "SETTINGS.INVALID_VALUE")] // money is a string
    [InlineData(true, "AdjustmentApprovalThresholdAmount", "\"1.005\"", "SETTINGS.INVALID_VALUE")]
    [InlineData(true, "DefaultTaxCategoryId", "\"0193a0aa-1111-7000-8000-000000000001\"", "COMMON.REFERENCE_NOT_FOUND")]
    public async Task An_invalid_value_is_refused_and_nothing_is_stored(bool branch, string key, string json, string code)
    {
        var url = branch ? Branch : Organization;

        var response = await PatchAsync(pharmacy.Owner, url, (key, JsonSerializer.Deserialize<JsonElement>(json)), (branch ? "AutoPrintReceipt" : "CollectNationalId", branch ? false : true));

        response.Status.Should().Be(400);
        response["errors"].GetProperty(key)[0].GetString().Should().Be(code);
        (await pharmacy.Owner.GetAsync(url))["items"].EnumerateArray().Should().OnlyContain(i => i.GetProperty("source").GetString() == "Default");
    }

    [Fact] // BR-02-022: the rule also holds when the two values come from different levels
    public async Task The_do_not_sell_window_stays_within_the_near_expiry_threshold_of_every_branch()
    {
        (await PatchAsync(pharmacy.Owner, Branch, ("DoNotSellWindowDays", 60))).Status.Should().Be(200);

        var organization = await PatchAsync(pharmacy.Owner, Organization, ("NearExpiryThresholdDays", 30));
        organization["errors"].GetProperty("DoNotSellWindowDays")[0].GetString().Should().Be("ORG.SETTING_CONFLICT");

        (await PatchAsync(pharmacy.Owner, Branch, ("DoNotSellWindowDays", 100), ("NearExpiryThresholdDays", 120))).Status.Should().Be(200, "E-11: the final values of one request count");
        (await pharmacy.Owner.DeleteAsync($"{Branch}/NearExpiryThresholdDays")).Status.Should().Be(400);
        (await ReadAsync(PharmacySettings.NearExpiryThresholdDays, pharmacy.BranchId)).Should().Be(120);
    }

    [Fact] // VR-10-023, FR-10-039
    public async Task Updates_need_the_current_etag_and_parallel_updates_have_one_winner()
    {
        (await pharmacy.Owner.PatchAsync(Branch, Values(("AutoPrintReceipt", false)))).Status.Should().Be(428);
        (await pharmacy.Owner.PatchAsync(Branch, Values(), (await pharmacy.Owner.GetAsync(Branch)).ETag)).Status.Should().Be(400);

        var etag = (await pharmacy.Owner.GetAsync(Branch)).ETag;
        var responses = await Task.WhenAll(Enumerable.Range(1, 6).Select(i => pharmacy.Owner.PatchAsync(Branch, Values(("NearExpiryThresholdDays", 100 + i)), etag)));

        responses.Select(r => r.Status).Should().BeEquivalentTo([200, 412, 412, 412, 412, 412]);
        var winner = responses.Single(r => r.Status == 200);
        winner.ETag.Should().NotBe(etag).And.Be((await pharmacy.Owner.GetAsync(Branch)).ETag);
    }

    [Fact] // US-10-18-AC3, US-10-19-AC3, US-02-07-AC6, TS-02-041, TS-10-092, TS-10-096
    public async Task Everyone_reads_settings_but_only_the_right_roles_change_them()
    {
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);
        (await cashier.GetAsync(Organization)).Status.Should().Be(200);
        (await cashier.GetAsync(Branch)).Status.Should().Be(200);
        (await cashier.GetAsync("/api/v1/settings/definitions")).Status.Should().Be(200);
        (await cashier.PatchAsync(Branch, Values(("AutoPrintReceipt", false)), "\"x\"")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");

        var manager = await pharmacy.UserAsync(SystemRoles.Manager);
        (await manager.PatchAsync(Organization, Values(("DigitStyle", "Arab")), "\"x\"")).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await manager.PatchAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/settings", Values(("AutoPrintReceipt", false)), "\"x\"")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
    }

    private sealed class OneTaxCategory(Guid id) : ITaxCategoryCheck
    {
        public Task<bool> IsActiveAsync(DbTransaction transaction, Guid organizationId, Guid taxCategoryId, CancellationToken cancellationToken) => Task.FromResult(taxCategoryId == id);
    }

    [Fact] // US-02-07-AC4; Catalog registers the real check
    public async Task The_default_tax_category_must_be_an_active_category()
    {
        var category = Guid.CreateVersion7();
        var service = new SettingsService(new Db(pharmacy.ConnectionString), [new OneTaxCategory(category)]);
        var actor = new Actor(pharmacy.OwnerId, pharmacy.OrganizationId, Guid.NewGuid(), "Owner", new HashSet<string>(), new HashSet<string>(), true, [], false);
        async Task<string?> SetAsync(Guid? id)
        {
            var etag = (await service.ViewAsync(pharmacy.OrganizationId, pharmacy.BranchId, CancellationToken.None)).ETag;
            var values = new Dictionary<string, JsonElement> { ["DefaultTaxCategoryId"] = JsonSerializer.SerializeToElement(id) };
            return (await service.UpdateAsync(actor, pharmacy.BranchId, values, etag, CancellationToken.None)).Error?.FieldErrors!["DefaultTaxCategoryId"][0];
        }

        (await SetAsync(Guid.CreateVersion7())).Should().Be("COMMON.REFERENCE_NOT_FOUND");
        (await SetAsync(category)).Should().BeNull();
        (await ReadAsync(PharmacySettings.DefaultTaxCategoryId, pharmacy.BranchId)).Should().Be(category);
        (await SetAsync(null)).Should().BeNull();
        (await ReadAsync(PharmacySettings.DefaultTaxCategoryId, pharmacy.BranchId)).Should().BeNull();
    }

    [Fact] // FR-10-037: each typed key exists, and its default is valid and has the declared type
    public async Task Every_typed_setting_can_be_read()
    {
        SettingsRegistry.All.Values.Should().OnlyContain(d => d.IsValid(d.Default));

        var keys = typeof(PharmacySettings).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => f.GetValue(null)!).ToList();
        keys.Select(k => (string)((dynamic)k).Key).Should().BeEquivalentTo(SettingsRegistry.All.Keys);
        foreach (dynamic key in keys)
        {
            await ReadAsync(key, pharmacy.BranchId);
        }

        (await ReadAsync(PharmacySettings.RoleDiscountLimits, null))["CASHIER"].Should().Be(5m);
        (await ReadAsync(PharmacySettings.CashVarianceTolerance, pharmacy.BranchId)).Should().Be(5.00m);
        await PatchAsync(pharmacy.Owner, Branch, ("CashVarianceTolerance", "7.50"));
        (await ReadAsync(PharmacySettings.CashVarianceTolerance, pharmacy.BranchId)).Should().Be(7.50m);
    }
}
