using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>Voiding a sale (US-06-20). Cross-branch calls (US-06-20-AC7): AuthorizationTests.</summary>
public sealed class SaleVoidTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    private const string Reason = "Wrong customer cart scanned";

    public override Task InitializeAsync() => Pharmacy.PricesIncludeTaxAsync(false);

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await base.DisposeAsync();
    }

    private Task<ApiResponse> VoidAsync(TestUser user, Guid sale, string? reason = Reason, Guid? overrideId = null, string? key = null)
        => user.PostAsync(Pharmacy.Url($"/{sale}/void"), new { reason, overrideId }, key: key ?? CashDrawer.NewKey());

    [Fact] // US-06-20-AC1, AC5, TS-06-114, TS-06-118 (CS-11); BR-04-032: also into an expired batch
    public async Task A_void_brings_stock_payments_and_cash_back_once()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var medicine = await Pharmacy.InStockAsync(0);
        var (b1, b2) = (await Pharmacy.BatchAsync(medicine, 12, today.AddDays(50), 6.25m), await Pharmacy.BatchAsync(medicine, 50, today.AddDays(90), 6.5m));
        var sold = Completed(await drawer.SellAsync(20, [Line(medicine, 2)], [Card(8), Cash(20)]));
        await Pharmacy.ExecuteAsync("UPDATE inventory.batches SET expiry_date = @today, status = 'Expired' WHERE id = @b", ("today", today), ("b", b1));
        var key = CashDrawer.NewKey();

        var voided = await VoidAsync(manager, sold.Id, key: key);

        voided.Status.Should().Be(200, voided.Text);
        (voided["status"].GetString(), voided["invoiceNumber"].GetString()).Should().Be(("Voided", sold["invoiceNumber"].GetString()));
        (voided["void"].GetProperty("reason").GetString(), voided["void"].GetProperty("voidedByUserId").GetGuid()).Should().Be((Reason, manager.Id));
        voided["payments"].EnumerateArray().Select(p => (p.GetProperty("method").GetString(), p.GetProperty("amount").GetDecimal())).Should().Equal(("Card", 8), ("Cash", 12), ("Card", -8), ("Cash", -12));
        ((await Pharmacy.BalanceAsync(b1)).OnHand, (await Pharmacy.BalanceAsync(b2)).OnHand).Should().Be((12, 50));
        (await drawer.LedgerSumAsync()).Should().Be(0);
        var audit = JsonSerializer.Deserialize<JsonElement>(await Pharmacy.ScalarAsync<string>("SELECT after_json::text FROM platform.audit_logs WHERE action = 'SALES.SALE_VOIDED' AND entity_id = @id", ("id", sold.Id)));
        (audit.GetProperty("reason").GetString(), audit.GetProperty("totalAmount").GetDecimal()).Should().Be((Reason, 20));

        (await VoidAsync(manager, sold.Id, key: key)).Text.Should().Be(voided.Text, "the stored answer is given again");
        var again = await Pharmacy.RefusedAsync(409, "SALES.SALE_NOT_VOIDABLE", () => VoidAsync(manager, sold.Id));
        again["reason"].GetString().Should().Be("NotCompleted");

        // US-06-10-AC5: the report counts the sale as voided only.
        var report = await manager.GetAsync($"{drawer.Url}/report");
        var sales = report["sales"];
        (sales.GetProperty("saleCount").GetInt32(), sales.GetProperty("totalAmount").GetDecimal(), sales.GetProperty("voidCount").GetInt32(), sales.GetProperty("voidAmount").GetDecimal()).Should().Be((0, 0, 1, 20));
        sales.GetProperty("payments").EnumerateArray().Select(p => (p.GetProperty("received").GetDecimal(), p.GetProperty("voided").GetDecimal())).Should().Equal((12, 12), (8, 8));
        (report["cashSales"].GetDecimal(), report["cashVoids"].GetDecimal()).Should().Be((12, 12));
    }

    [Fact] // US-06-20 edge case: a free sale has no money to give back
    public async Task A_free_sale_is_voided_without_payments()
    {
        var drawer = await CashDrawer.OpenAsync(Pharmacy.Owner);
        var medicine = await Pharmacy.InStockAsync(10);
        var sold = Completed(await drawer.SellAsync(0, [Line(medicine, discount: Percent(100))], []));

        (await VoidAsync(Pharmacy.Owner, sold.Id))["payments"].GetArrayLength().Should().Be(0);
        (await drawer.LedgerSumAsync()).Should().Be(0);
        (await drawer.CloseAsync(0)).Status.Should().Be(200);
    }

    [Fact] // US-06-20-AC6, TS-06-119, TS-06-120; OverrideContexts.SaleVoid
    public async Task Without_the_permission_a_manager_approves_the_void_of_this_sale()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var medicine = await Pharmacy.InStockAsync(100);
        var (sale, other) = ((await drawer.SoldAsync(10, Line(medicine))).Id, (await drawer.SoldAsync(10, Line(medicine))).Id);

        var refused = await Pharmacy.RefusedAsync(403, "IDENTITY.PERMISSION_DENIED", () => VoidAsync(drawer.User, sale));
        var overrideId = await drawer.User.GrantAsync(manager, refused["requiredOverride"]);
        await Pharmacy.RefusedAsync(422, "SALES.OVERRIDE_INVALID", () => VoidAsync(drawer.User, other, overrideId: overrideId));
        (await VoidAsync(drawer.User, sale, "short", overrideId)).FieldError("reason").Should().Be("SALES.REASON_REQUIRED");

        (await VoidAsync(drawer.User, sale, overrideId: overrideId)).Status.Should().Be(200);

        (await Pharmacy.ScalarAsync<string>("SELECT after_json->>'approvedBy' FROM platform.audit_logs WHERE action = 'SALES.SALE_VOIDED' AND entity_id = @id", ("id", sale))).Should().Be(manager.Id.ToString());
        (await VoidAsync(manager, Guid.NewGuid())).Code.Should().Be("COMMON.NOT_FOUND");
    }

    [Fact] // US-06-20-AC2, AC3 (session), TS-06-115, TS-06-116
    public async Task Only_a_sale_of_today_in_an_open_session_can_be_voided()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var medicine = await Pharmacy.InStockAsync(100);
        var sale = (await drawer.SoldAsync(10, Line(medicine))).Id;

        await Pharmacy.OnBusinessDateAsync(sale, -1);
        (await Pharmacy.RefusedAsync(409, "SALES.SALE_NOT_VOIDABLE", () => VoidAsync(manager, sale)))["reason"].GetString().Should().Be("OtherBusinessDate");
        await Pharmacy.OnBusinessDateAsync(sale, 1);

        (await drawer.CloseAsync(10)).Status.Should().Be(200);
        (await Pharmacy.RefusedAsync(409, "SALES.SALE_NOT_VOIDABLE", () => VoidAsync(manager, sale)))["reason"].GetString().Should().Be("CashSessionClosed");
    }

    [Fact] // BR-06-028: the cash was taken to the bank
    public async Task The_cash_must_still_be_in_the_drawer()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var sale = (await drawer.SoldAsync(10, Line(await Pharmacy.InStockAsync(10)))).Id;
        (await drawer.MoveAsync(manager, "CashOut", 1)).Status.Should().Be(201);

        await Pharmacy.RefusedAsync(422, "SALES.REFUND_EXCEEDS_CASH_AVAILABLE", () => VoidAsync(manager, sale));
    }

    [Fact] // US-06-20-AC5 with simultaneous requests
    public async Task Simultaneous_voids_reverse_the_sale_once()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var medicine = await Pharmacy.InStockAsync(10);
        var sale = (await drawer.SoldAsync(10, Line(medicine))).Id;

        var answers = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => VoidAsync(manager, sale)));

        answers.Select(a => a.Status).Order().Should().Equal(200, 409, 409, 409, 409, 409);
        (await drawer.LedgerSumAsync()).Should().Be(0);
    }

    [Fact] // US-06-10-AC6: a void is in the count or refused
    public async Task Voids_and_the_close_of_the_session_never_mix()
    {
        var (manager, drawer) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync());
        var medicine = await Pharmacy.InStockAsync(1000);
        var sales = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            sales.Add((await drawer.SoldAsync(10, Line(medicine))).Id);
        }

        var voids = sales.Select(id => VoidAsync(manager, id)).ToList();
        var closed = await drawer.CloseAsync(0, "Counted while sales were voided");
        var answers = await Task.WhenAll(voids);

        closed.Status.Should().Be(200, closed.Text);
        answers.Should().OnlyContain(a => a.Status == 200 || (a.Status == 409 && a.Code == "SALES.SALE_NOT_VOIDABLE"));
        closed["closing"].GetProperty("expectedCash").GetDecimal().Should().Be(10 * answers.Count(a => a.Status == 409));
    }

    [Fact] // TS-06-121 (CS-10)
    public async Task A_failure_at_any_write_leaves_the_sale_as_it_was()
    {
        var (manager, drawer, key) = (await Pharmacy.UserAsync(SystemRoles.Manager), await Pharmacy.DrawerAsync(), CashDrawer.NewKey());
        var sale = (await drawer.SoldAsync(10, Line(await Pharmacy.InStockAsync(10)))).Id;

        await Pharmacy.AssertNoTraceAsync(
            ["platform.idempotency_records", "inventory.stock_movements", "inventory.batch_balances", "sales.sales", "sales.payments", "sales.cash_movements", "platform.audit_logs"], async () =>
            {
                var failed = await VoidAsync(manager, sale, key: key);
                failed.Status.Should().Be(500, failed.Text);
                throw new InvalidOperationException(failed.Code);
            });

        (await VoidAsync(manager, sale, key: key)).Status.Should().Be(200);
    }
}
