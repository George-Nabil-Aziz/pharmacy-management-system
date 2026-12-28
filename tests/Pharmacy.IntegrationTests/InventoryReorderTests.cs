using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.Modules.Inventory.Infrastructure.Reordering;
using static Pharmacy.IntegrationTests.StockData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-16 and the low-stock part of US-10-09.</summary>
public sealed class InventoryReorderTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private Task RunJobAsync() => ActivatorUtilities.CreateInstance<LowStockJob>(Pharmacy.Factory.Services).RunAsync(CancellationToken.None);

    private async Task<Guid> MedicineAsync(int min = 30, int max = 120, object? overrides = null)
    {
        var medicine = (await Pharmacy.MedicineAsync(overrides ?? new { packSize = 30 })).Id;
        var saved = await Pharmacy.Owner.PutAsync($"{Url}/reorder-settings/{medicine}", new { minQuantity = min, maxQuantity = max });
        saved.Status.Should().Be(200, saved.Text);
        return medicine;
    }

    private Task<long> NotificationsAsync(Guid medicine) => Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications WHERE type = 'LOW_STOCK' AND entity_id = @m", ("m", medicine));

    private Task<bool> IsLowAsync(Guid medicine) => Pharmacy.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM inventory.low_stock WHERE medicine_id = @m)", ("m", medicine));

    private async Task<JsonElement?> LowRowAsync(Guid medicine)
        => (await Pharmacy.Owner.GetAsync($"{Url}/low-stock"))["items"].EnumerateArray().Where(i => i.GetProperty("medicine").GetProperty("id").GetGuid() == medicine).Select(i => (JsonElement?)i).SingleOrDefault();

    [Fact] // US-04-16-AC1, TS-04-110
    public async Task A_setting_is_created_and_changed_with_its_etag()
    {
        var medicine = await MedicineAsync();
        var url = $"{Url}/reorder-settings/{medicine}";
        var setting = (await Pharmacy.Owner.GetAsync($"{Url}/reorder-settings?pageSize=100"))["items"].EnumerateArray().Single(s => s.GetProperty("medicine").GetProperty("id").GetGuid() == medicine);
        var etag = setting.GetProperty("etag").GetString();

        (await Pharmacy.Owner.PutAsync(url, new { minQuantity = 50, maxQuantity = 40 }, etag)).FieldError("minQuantity").Should().Be("INVENTORY.REORDER_SETTING_INVALID");
        (await Pharmacy.Owner.PutAsync(url, new { minQuantity = 5, maxQuantity = 40 })).Status.Should().Be(428);
        (await Pharmacy.Owner.PutAsync(url, new { minQuantity = 5, maxQuantity = 40 }, "\"1\"")).Status.Should().Be(412);
        var changed = await Pharmacy.Owner.PutAsync(url, new { minQuantity = 5, maxQuantity = 40, isActive = false }, etag);
        (changed["minQuantity"].GetInt32(), changed["isActive"].GetBoolean()).Should().Be((5, false));
        (await Pharmacy.AuditCountAsync("INVENTORY.REORDER_SETTING_CHANGED", medicine)).Should().Be(2);
        (await Pharmacy.Owner.PutAsync($"{Url}/reorder-settings/{Guid.NewGuid()}", new { minQuantity = 5, maxQuantity = 40 })).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // US-04-16-AC1: changing a setting needs its ETag, so one of hundreds has to be found
    public async Task The_setting_of_one_medicine_is_found()
    {
        var (medicine, _) = (await MedicineAsync(5, 40), await MedicineAsync());
        async Task<IEnumerable<Guid>> Found(Guid id) => (await Pharmacy.Owner.GetAsync($"{Url}/reorder-settings?medicineId={id}"))["items"].EnumerateArray().Select(s => s.GetProperty("medicine").GetProperty("id").GetGuid());
        (await Found(medicine)).Should().Equal(medicine);
        (await Found(Guid.NewGuid())).Should().BeEmpty();
    }

    [Fact] // US-04-16-AC2, AC3, AC4, AC6, TS-04-111 … TS-04-113, TS-04-115, TS-10-054
    public async Task Falling_below_the_minimum_notifies_once_until_the_stock_is_back()
    {
        var context = await Pharmacy.StockContextAsync();
        var keeper = await Pharmacy.UserAsync("INVENTORY");
        var medicine = await MedicineAsync();
        await Pharmacy.BatchAsync(medicine, 35);
        await RunJobAsync();
        (await LowRowAsync(medicine)).Should().BeNull();

        await Pharmacy.SellAsync(context, Line(medicine, 17));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunJobAsync()));

        (await NotificationsAsync(medicine)).Should().Be(1);
        var notification = (await keeper.GetAsync("/api/v1/notifications?limit=100"))["items"].EnumerateArray().Single(n => n.GetProperty("entity").GetProperty("id").GetGuid() == medicine);
        (notification.GetProperty("parameters").GetProperty("sellableQty").GetInt32(), notification.GetProperty("parameters").GetProperty("reorderMin").GetInt32()).Should().Be((18, 30));
        var row = (await LowRowAsync(medicine))!.Value;
        (row.GetProperty("sellable").GetInt32(), row.GetProperty("suggestedQuantity").GetInt32(), row.GetProperty("suggestedPacks").GetInt32()).Should().Be((18, 102, 4));
        row.GetProperty("lowStockSince").ValueKind.Should().Be(JsonValueKind.String);

        await Pharmacy.SellAsync(context, Line(medicine, 8));
        await RunJobAsync();
        (await NotificationsAsync(medicine)).Should().Be(1, "it was low before");

        await Pharmacy.BatchAsync(medicine, 30);
        await RunJobAsync();
        (await IsLowAsync(medicine)).Should().BeFalse();
        await Pharmacy.SellAsync(context, Line(medicine, 20));
        await RunJobAsync();
        (await IsLowAsync(medicine)).Should().BeTrue();
        (await NotificationsAsync(medicine)).Should().Be(1, "at most one in 24 hours (FR-10-025)");
    }

    [Fact] // US-04-16-AC7, US-10-09-AC3, TS-04-116, TS-10-056 (another organization: D-03)
    public async Task Only_authorized_users_of_the_branch_change_levels_and_are_notified()
    {
        var (cashier, elsewhere) = (await Pharmacy.UserAsync("CASHIER"), await Pharmacy.UserAsync("MANAGER", branches: Pharmacy.OtherBranchId));
        var medicine = await MedicineAsync();
        var url = $"{Url}/reorder-settings/{medicine}";
        (await cashier.PutAsync(url, new { minQuantity = 5, maxQuantity = 40 })).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await elsewhere.PutAsync(url, new { minQuantity = 5, maxQuantity = 40 })).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");

        await Pharmacy.BatchAsync(medicine, 1);
        await RunJobAsync();
        (await NotificationsAsync(medicine)).Should().Be(1);
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_recipients WHERE user_id = ANY(@u)", ("u", new[] { cashier.Id, elsewhere.Id }))).Should().Be(0);
    }

    [Fact] // US-04-16-AC5, TS-04-114: no movement, the stock just stopped being sellable
    public async Task Stock_that_expires_is_noticed()
    {
        var medicine = await MedicineAsync();
        await Pharmacy.BatchAsync(medicine, 35, (await Pharmacy.StockContextAsync()).BusinessDate);
        await RunJobAsync();
        (await NotificationsAsync(medicine)).Should().Be(1);
    }

    [Fact] // FR-03-011; an inactive setting turns the default off
    public async Task The_default_minimum_of_the_catalog_counts_for_medicines_the_branch_has()
    {
        var stocked = (await Pharmacy.MedicineAsync(new { defaultMinStock = 10 })).Id;
        var never = (await Pharmacy.MedicineAsync(new { defaultMinStock = 10 })).Id;
        await Pharmacy.BatchAsync(stocked, 9);
        await RunJobAsync();
        ((await IsLowAsync(stocked)), (await IsLowAsync(never))).Should().Be((true, false));
        (await LowRowAsync(stocked))!.Value.GetProperty("suggestedPacks").ValueKind.Should().Be(JsonValueKind.Null);

        await Pharmacy.Owner.PutAsync($"{Url}/reorder-settings/{stocked}", new { minQuantity = 10, maxQuantity = 20, isActive = false });
        await RunJobAsync();
        (await IsLowAsync(stocked)).Should().BeFalse();
    }

    [Theory] // FR-04-046 (amended 2026-12-28, owner decision): nobody orders a deactivated medicine
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_deactivated_medicine_is_not_low_until_it_is_active_again(bool hasLevels)
    {
        var name = CatalogData.Unique("Retired");
        var medicine = hasLevels ? await MedicineAsync(overrides: new { tradeNameEn = name }) : (await Pharmacy.MedicineAsync(new { tradeNameEn = name, defaultMinStock = 30 })).Id;
        await Pharmacy.BatchAsync(medicine, 10);
        async Task<(bool Listed, bool Filtered, bool Marked)> SeenAsync()
        {
            async Task<List<bool>> Rows(string query) => [.. (await Pharmacy.Owner.GetAsync($"{Url}/stock?search={name}{query}"))["items"].EnumerateArray().Select(r => r.GetProperty("isLow").GetBoolean())];
            return (await LowRowAsync(medicine) is not null, (await Rows("&lowStock=true")).Count == 1, (await Rows("")).Single());
        }

        (await Pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{medicine}/deactivate", new { reason = "Not sold any more", acknowledgeStock = true })).Status.Should().Be(200);
        await RunJobAsync();
        (await SeenAsync()).Should().Be((false, false, false));
        ((await IsLowAsync(medicine)), (await NotificationsAsync(medicine))).Should().Be((false, 0L));

        (await Pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{medicine}/reactivate")).Status.Should().Be(200);
        await RunJobAsync();
        (await SeenAsync()).Should().Be((true, true, true));
        ((await IsLowAsync(medicine)), (await NotificationsAsync(medicine))).Should().Be((true, 1L));

        await Pharmacy.Owner.PostAsync($"{CatalogData.Medicines}/{medicine}/deactivate", new { reason = "Not sold any more", acknowledgeStock = true });
        await RunJobAsync();
        (await IsLowAsync(medicine)).Should().BeFalse("the job forgets it");
    }

    [Fact] // US-04-07-AC3, TS-04-050
    public async Task The_overview_marks_and_filters_low_stock()
    {
        var name = CatalogData.Unique("Lowmark");
        var low = await MedicineAsync(overrides: new { tradeNameEn = name });
        var absent = await MedicineAsync(overrides: new { tradeNameEn = name + " b" });
        var enough = (await Pharmacy.MedicineAsync(new { tradeNameEn = name + " c" })).Id;
        await Pharmacy.BatchAsync(low, 10);
        await Pharmacy.BatchAsync(enough, 10);

        async Task<IEnumerable<(Guid, bool, int?)>> Rows(string query) => (await Pharmacy.Owner.GetAsync($"{Url}/stock?search={name}{query}"))["items"].EnumerateArray()
            .Select(r => (r.GetProperty("medicine").GetProperty("id").GetGuid(), r.GetProperty("isLow").GetBoolean(), r.GetProperty("reorderMin").ValueKind == JsonValueKind.Null ? (int?)null : r.GetProperty("reorderMin").GetInt32()));
        (await Rows("")).Should().Equal((low, true, 30), (enough, false, null));
        (await Rows("&lowStock=true")).Should().Equal((low, true, 30));
        (await Rows("&includeZero=true")).Should().Equal((low, true, 30), (absent, true, 30), (enough, false, null));
    }

    [Fact] // FR-04-045
    public async Task Settings_are_imported_from_a_file()
    {
        var medicines = await Pharmacy.MedicinesAsync(2);
        var codes = new List<string>();
        foreach (var medicine in medicines)
        {
            codes.Add(await Pharmacy.ScalarAsync<string>("SELECT code FROM catalog.medicines WHERE id = @m", ("m", medicine)));
        }

        async Task<ApiResponse> Import(string rows)
        {
            using var form = new MultipartFormDataContent { { new StringContent("medicineCode,minQuantity,maxQuantity\n" + rows), "file", "levels.csv" } };
            return await Pharmacy.Owner.PostAsync($"{Url}/reorder-settings/import", form);
        }

        (await Import($"{codes[0]},9,5\nNOPE,1,2\n{codes[1]},1,2\n{codes[1]},1,2"))["rowErrors"].EnumerateArray().Select(e => (e.GetProperty("row").GetInt32(), e.GetProperty("code").GetString()))
            .Should().Equal((2, "INVENTORY.REORDER_SETTING_INVALID"), (3, "COMMON.NOT_FOUND"), (5, "COMMON.DUPLICATE"));
        (await Import($"{codes[0]},5,9\n{codes[1]},1,2"))["imported"].GetInt32().Should().Be(2);
        (await Import($"{codes[0]},6,9"))["imported"].GetInt32().Should().Be(1);
        (await Pharmacy.ScalarAsync<int>("SELECT min_quantity FROM inventory.reorder_settings WHERE medicine_id = @m", ("m", medicines[0]))).Should().Be(6);
    }
}

/// <summary>Settings belong to the branch, so this runs in its own pharmacy.</summary>
public sealed class InventoryAlertSettingsTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private Task SetAsync(string key, string value)
        => Pharmacy.ExecuteAsync("INSERT INTO org.branch_settings (organization_id, branch_id, key, value, updated_by) VALUES (@o, @b, @k, @v::jsonb, @u) ON CONFLICT (organization_id, branch_id, key) DO UPDATE SET value = EXCLUDED.value",
            ("o", Pharmacy.OrganizationId), ("b", Pharmacy.BranchId), ("k", key), ("v", value), ("u", Pharmacy.OwnerId));

    [Fact] // FR-10-025, FR-10-026, TS-10-055
    public async Task No_alerts_are_sent_while_they_are_turned_off()
    {
        await SetAsync("LowStockNotificationsEnabled", "false");
        await SetAsync("ExpiryNotificationsEnabled", "false");
        var medicine = (await Pharmacy.MedicineAsync(new { defaultMinStock = 10 })).Id;
        var batch = await Pharmacy.BatchAsync(medicine, 5, (await Pharmacy.StockContextAsync()).BusinessDate);
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET status = 'Active' WHERE id = @b", ("b", batch));

        await ActivatorUtilities.CreateInstance<LowStockJob>(Pharmacy.Factory.Services).RunAsync(CancellationToken.None);
        await InventoryExpiryTests.RunJobAsync(Pharmacy, InventoryExpiryTests.Noon(await Pharmacy.StockContextAsync()));

        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notifications")).Should().Be(0);
        (await Pharmacy.BalanceAsync(batch)).Status.Should().Be("Expired", "the status does not depend on the setting");
        await SetAsync("ExpiryNotificationsEnabled", "true");
        await InventoryExpiryTests.RunJobAsync(Pharmacy, InventoryExpiryTests.Noon(await Pharmacy.StockContextAsync()));
        (await Pharmacy.ScalarAsync<string>("SELECT type FROM platform.notifications")).Should().Be("EXPIRED_DETECTED", "the batch was not forgotten");
    }
}
