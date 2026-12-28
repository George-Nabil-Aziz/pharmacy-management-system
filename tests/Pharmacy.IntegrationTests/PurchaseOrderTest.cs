using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>Base of the purchase order tests: the keeper writes the orders and the manager approves them.</summary>
public abstract class PurchaseOrderTest(TestPharmacy pharmacy) : ReceiptTest(pharmacy)
{
    protected const string Reason = "Ordered from another supplier";

    protected string Orders { get; } = $"/api/v1/branches/{pharmacy.BranchId}/purchase-orders";

    protected string BranchSettings { get; } = $"/api/v1/branches/{pharmacy.BranchId}/settings";

    protected static object Ordered(Guid medicine, int packs = 10, decimal? cost = 100m, int bonus = 0) => new { medicineId = medicine, orderedPacks = packs, expectedBonusPacks = bonus, expectedUnitCostPerPack = cost };

    protected object Order(params object[] lines) => Order(Supplier, lines);

    protected object Order(Guid supplier, params object[] lines) => new { supplierId = supplier, expectedDeliveryDate = Date(Today.AddDays(11)), lines };

    protected Task<ApiResponse> CreateAsync(object order, TestUser? user = null, string? key = null) => (user ?? Keeper).PostAsync(Orders, order, key: key ?? Guid.NewGuid().ToString());

    protected async Task<ApiResponse> CreatedAsync(params object[] lines) => Ok(await CreateAsync(Order(lines)), 201);

    protected Task<ApiResponse> DoAsync(Guid order, string step, TestUser? user = null, object? body = null, string? ifMatch = null) => (user ?? Manager).PostAsync($"{Orders}/{order}/{step}", body, ifMatch);

    protected async Task<ApiResponse> SubmittedAsync(params object[] lines) => Ok(await DoAsync((await CreatedAsync(lines)).Id, "submit", Keeper));

    protected async Task<ApiResponse> ApprovedAsync(params object[] lines) => Ok(await DoAsync((await SubmittedAsync(lines)).Id, "approve"));

    protected async Task<ApiResponse> OrderAsync(Guid order) => Ok(await Pharmacy.Owner.GetAsync($"{Orders}/{order}"));

    protected Task<long> NotifiedAsync(TestUser user, string type, Guid order) => Pharmacy.ScalarAsync<long>(
        "SELECT count(*) FROM platform.notifications n JOIN platform.notification_recipients r ON r.notification_id = n.id WHERE n.type = @t AND n.entity_id = @e AND r.user_id = @u", ("t", type), ("e", order), ("u", user.Id));

    protected static void Refused(ApiResponse response, int status, string code) => (response.Status, response.Code).Should().Be((status, code), response.Text);

    /// <summary>A setting for the time of one action.</summary>
    protected async Task WithAsync(string url, string key, object value, object normal, Func<Task> action)
    {
        await SetAsync(url, key, value);
        try
        {
            await action();
        }
        finally
        {
            await SetAsync(url, key, normal);
        }
    }
}
