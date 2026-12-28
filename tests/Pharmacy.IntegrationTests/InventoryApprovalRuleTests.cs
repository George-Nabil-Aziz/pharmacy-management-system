using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-11: the adjustments that need a second person whatever they are worth (owner decisions of 2026-12-27).</summary>
public sealed class InventoryApprovalRuleTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private string Adjustments => Url + "/adjustments";

    private static string Key() => Guid.NewGuid().ToString();

    private async Task<Guid> MedicineAsync(decimal? lastCost = null, object? overrides = null)
    {
        var medicine = (await Pharmacy.MedicineAsync(overrides)).Id;
        if (lastCost is { } cost)
        {
            await Pharmacy.ExecuteAsync("UPDATE catalog.medicines SET last_purchase_cost = @cost WHERE id = @m", ("cost", cost), ("m", medicine));
        }

        return medicine;
    }

    private static object Found(Guid medicine, decimal? cost, string reason = "FoundStock")
        => new { quantity = 1, reasonCode = reason, newBatch = new { medicineId = medicine, batchNumber = "F1", expiry = "10/2031", unitCost = cost } };

    private static object Correct(Guid batch, string direction) => new { batchId = batch, direction, quantity = 1, reasonCode = "CountCorrection" };

    private static object Relabel(Guid batch, DateOnly expiry) => new { batchId = batch, quantity = 1, reasonCode = "Reclassification", newBatch = new { expiry = $"{expiry:yyyy-MM-dd}" } };

    private static async Task<ApiResponse> SubmitAsync(string path, TestUser user, params object[] lines)
    {
        var draft = await user.PostAsync(path, new { lines });
        draft.Status.Should().Be(201, draft.Text);
        var submitted = await user.PostAsync($"{path}/{draft.Id}/submit", key: Key());
        submitted.Status.Should().Be(200, submitted.Text);
        return submitted;
    }

    private async Task<string?> StatusAsync(params object[] lines) => (await SubmitAsync(Adjustments, Pharmacy.Owner, lines))["status"].GetString();

    [Theory] // US-04-11-AC9, TS-04-194, BR-04-034
    [InlineData("5", "0", "PendingApproval")]
    [InlineData("5", "4.9999", "PendingApproval")]
    [InlineData("5", "5", "Posted")]
    [InlineData("5", "5.0001", "Posted")]
    [InlineData("5", null, "Posted")]
    [InlineData("0", null, "PendingApproval")]
    [InlineData(null, null, "PendingApproval")]
    [InlineData(null, "0", "PendingApproval")]
    [InlineData(null, "0.0001", "Posted")]
    [InlineData("0", "0.0001", "Posted")]
    public async Task Found_stock_without_a_plausible_cost_needs_approval(string? last, string? typed, string status)
    {
        static decimal? Cost(string? text) => text is null ? null : decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

        (await StatusAsync(Found(await MedicineAsync(Cost(last)), Cost(typed)))).Should().Be(status);
        (await StatusAsync(Found(await MedicineAsync(Cost(last)), Cost(typed), "CountCorrection"))).Should().Be(status, "the reason does not matter");
    }

    [Fact] // US-04-11-AC9, US-04-12-AC2, BR-04-014, BR-G-28: one line is enough, the other rules stay, and nobody approves alone
    public async Task Cheap_found_stock_waits_for_another_person()
    {
        var (cheap, usual) = (await MedicineAsync(5), await MedicineAsync(5));
        (await StatusAsync(Found(await MedicineAsync(5, new { prescriptionClass = "Controlled" }), 5))).Should().Be("PendingApproval", "a controlled medicine always waits");
        (await StatusAsync(Found(await MedicineAsync(5), 1000.01m))).Should().Be("PendingApproval", "the value still counts");
        var manager = await Pharmacy.UserAsync("MANAGER");

        var waiting = await SubmitAsync(Adjustments, manager, Found(usual, 5), Found(cheap, 1));

        waiting["status"].GetString().Should().Be("PendingApproval");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = ANY(@m)", ("m", new[] { cheap, usual }))).Should().Be(0);
        (await manager.PostAsync($"{Adjustments}/{waiting.Id}/approve", key: Key())).Code.Should().Be("INVENTORY.SELF_APPROVAL_NOT_ALLOWED");
        (await Pharmacy.Owner.PostAsync($"{Adjustments}/{waiting.Id}/approve", key: Key()))["status"].GetString().Should().Be("Posted");
    }

    [Theory] // US-04-11-AC10, TS-04-195, BR-04-035: a batch may not be sold any more on the day that is printed on it
    [InlineData(0, 1, "PendingApproval")]
    [InlineData(-30, 300, "PendingApproval")]
    [InlineData(1, 300, "Posted")]
    [InlineData(-30, 0, "Posted")]
    [InlineData(1, -1, "Posted")]
    public async Task Expired_stock_becomes_sellable_only_with_approval(int from, int to, string status)
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 5, today.AddDays(from), 0.01m);

        (await StatusAsync(Relabel(batch, today.AddDays(to)))).Should().Be(status);

        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(status == "Posted" ? 4 : 5);
    }

    [Fact] // US-04-11-AC10, US-04-12-AC2, BR-G-28
    public async Task The_submitter_cannot_approve_the_new_expiry_date()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 5, today, 0.01m);
        var manager = await Pharmacy.UserAsync("MANAGER");
        var waiting = await SubmitAsync(Adjustments, manager, Relabel(batch, today.AddDays(90)));

        (await manager.PostAsync($"{Adjustments}/{waiting.Id}/approve", key: Key())).Code.Should().Be("INVENTORY.SELF_APPROVAL_NOT_ALLOWED");
        (await Pharmacy.Owner.PostAsync($"{Adjustments}/{waiting.Id}/approve", key: Key()))["status"].GetString().Should().Be("Posted");
        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(4);
    }

    [Fact] // US-04-11-AC10: the same with two lines instead of a reclassification
    public async Task Moving_expired_stock_with_two_lines_needs_approval_too()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var (medicine, other) = (await MedicineAsync(), await MedicineAsync());
        var expired = await Pharmacy.BatchAsync(medicine, 5, today, 0.01m);
        var fresh = await Pharmacy.BatchAsync(medicine, 5, today.AddDays(1), 0.01m);

        (await StatusAsync(Correct(expired, "Decrease"), Found(medicine, 1))).Should().Be("PendingApproval");
        (await StatusAsync(Correct(expired, "Decrease"), Correct(fresh, "Increase"))).Should().Be("PendingApproval");

        (await StatusAsync(Correct(expired, "Decrease"), Found(other, 1))).Should().Be("Posted", "another medicine");
        (await StatusAsync(Correct(expired, "Increase"), Correct(fresh, "Decrease"))).Should().Be("Posted", "the other way round nothing becomes sellable");
        (await StatusAsync(Correct(expired, "Decrease"))).Should().Be("Posted");
    }

    [Theory] // US-04-11-AC10: the calendar of the branch decides; these two never have the same date
    [InlineData("Pacific/Kiritimati", "PendingApproval")]
    [InlineData("Pacific/Pago_Pago", "Posted")]
    public async Task The_time_zone_of_the_branch_decides_what_has_expired(string zone, string status)
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(14)); // today in Kiritimati
        await Pharmacy.ExecuteAsync("UPDATE org.branches SET time_zone = @zone WHERE id = @b", ("zone", zone), ("b", Pharmacy.OtherBranchId));
        var batch = await Pharmacy.BatchAsync(await MedicineAsync(), 5, day, 0.01m, branch: Pharmacy.OtherBranchId);

        var submitted = await SubmitAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/inventory/adjustments", Pharmacy.Owner, Relabel(batch, day.AddDays(90)));

        submitted["status"].GetString().Should().Be(status);
    }
}
