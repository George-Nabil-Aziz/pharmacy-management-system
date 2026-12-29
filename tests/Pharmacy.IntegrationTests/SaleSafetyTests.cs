using System.Diagnostics;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Identity.Domain;
using Xunit.Abstractions;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// US-06-14: a sale happens once and completely, or not at all. After every test stock, sales, payments, drawers and invoice
/// numbers must agree, and the numbers have no gap.
/// </summary>
public sealed class SaleSafetyTests(TestPharmacy pharmacy, ITestOutputHelper output) : InventoryTest(pharmacy), IAsyncLifetime
{
    // Every table a sale writes, in the order it does.
    private static readonly string[] Written =
    [
        "platform.idempotency_records", "identity.manager_overrides", "inventory.stock_movements", "inventory.batch_balances", "sales.cash_movements", "org.document_sequences",
        "sales.sales", "sales.sale_lines", "sales.sale_line_allocations", "sales.payments", "sales.invoice_snapshots", "platform.audit_logs",
    ];

    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await base.DisposeAsync();
    }

    private Task<int> OnHandAsync(Guid medicine) => Pharmacy.ScalarAsync<int>("SELECT sum(on_hand)::integer FROM inventory.batch_balances WHERE medicine_id = @m", ("m", medicine));

    private Task<long> SalesAsync() => Pharmacy.ScalarAsync<long>("SELECT count(*) FROM sales.sales");

    /// <summary>Drawers of different cashiers.</summary>
    private async Task<IReadOnlyList<CashDrawer>> DrawersAsync(int count) => await Task.WhenAll(Enumerable.Range(0, count).Select(_ => Pharmacy.DrawerAsync()));

    [Fact] // US-06-14-AC2, AC3, AC4, TS-06-082, TS-06-083, TS-06-084 (CS-11, NFR-06-005): also what a client does that lost the answer
    public async Task One_hundred_identical_requests_are_one_sale()
    {
        var (drawer, medicine, key) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(1000), CashDrawer.NewKey());
        var before = await SalesAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, 100).Select(_ => drawer.SellAsync(10, [Line(medicine)], key: key)));
        var later = await drawer.SellAsync(10, [Line(medicine)], key: key);

        answers.Append(later).Should().OnlyContain(a => a.Status == 201);
        answers.Append(later).Select(a => a.Text).Distinct().Should().ContainSingle("everybody gets the stored answer");
        (await SalesAsync()).Should().Be(before + 1);
        (await OnHandAsync(medicine)).Should().Be(990);
        (await drawer.LedgerSumAsync()).Should().Be(10);
        await Pharmacy.RefusedAsync(422, "COMMON.IDEMPOTENCY_KEY_REUSED", () => drawer.SellAsync(20, [Line(medicine, 2)], key: key));
    }

    [Fact] // US-06-14-AC8, TS-06-088
    public async Task The_same_key_of_another_cashier_is_another_sale()
    {
        var (drawers, medicine, key) = (await DrawersAsync(2), await Pharmacy.InStockAsync(100), CashDrawer.NewKey());

        var sales = await Task.WhenAll(drawers.Select(d => d.SellAsync(10, [Line(medicine)], key: key)));

        sales.Select(s => Completed(s).Id).Should().OnlyHaveUniqueItems();
        (await OnHandAsync(medicine)).Should().Be(80);
    }

    [Fact] // US-06-14-AC1, TS-06-080, TS-06-081 (CS-01): the stock is spread over batches, so the choice changes while others wait
    public async Task Many_cashiers_never_oversell_the_last_units()
    {
        var drawers = await DrawersAsync(10);
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        for (var run = 0; run < 3; run++)
        {
            var medicine = await Pharmacy.InStockAsync(0);
            foreach (var quantity in new[] { 2, 1, 3 })
            {
                await Pharmacy.BatchAsync(medicine, quantity, today.AddDays(100 + quantity));
            }

            var answers = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => drawers[i % 10].SellAsync(1, [Line(medicine, 1, "BaseUnit")])));

            answers.Count(a => a.Status == 201).Should().Be(6);
            answers.Where(a => a.Status != 201).Should().OnlyContain(a => a.Status == 409 && a.Code == "INVENTORY.INSUFFICIENT_STOCK");
            (await OnHandAsync(medicine)).Should().Be(0);
        }
    }

    [Fact] // US-06-14-AC6, TS-06-086
    public async Task Carts_in_opposite_order_do_not_block_each_other()
    {
        var drawers = await DrawersAsync(8); // one sale each: a queue longer than the lock timeout of 3 seconds would give 503
        var (m, n) = (await Pharmacy.InStockAsync(1000), await Pharmacy.InStockAsync(1000));

        var answers = await Task.WhenAll(drawers.Select((d, i) => d.SellAsync(20, i % 2 == 0 ? [Line(m), Line(n)] : [Line(n), Line(m)])));

        answers.Should().OnlyContain(a => a.Status == 201);
        (await OnHandAsync(m), await OnHandAsync(n)).Should().Be((920, 920));
    }

    [Fact] // US-06-14-AC5, US-06-07-AC6, TS-06-085, TS-06-039 (CS-10)
    public async Task A_failure_at_any_write_leaves_nothing_and_the_same_key_succeeds_later()
    {
        var (drawer, medicine, key, cartId) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(100), CashDrawer.NewKey(), Guid.CreateVersion7());
        var overrideId = await drawer.User.GrantAsync(Pharmacy.Owner, cartId, 50);
        Task<ApiResponse> Sell() => drawer.User.PostAsync(Pharmacy.Url(), new
        {
            cashSessionId = drawer.Id, cartId, overrideId, approvedDiscountPercent = 50, lines = new[] { Line(medicine, 2, discount: Percent(50)) }, payments = new[] { Card(4), Cash(10) }, expectedTotal = 10,
        }, key: key);
        var first = await drawer.SoldAsync(10, Line(medicine));

        await Pharmacy.AssertNoTraceAsync(Written, async () =>
        {
            var failed = await Sell();
            failed.Status.Should().Be(500, failed.Text);
            throw new InvalidOperationException(failed.Code);
        });

        var sold = Completed(await Sell());
        sold.Number().Should().Be(first.Number() + 1, "the failed attempts used no number");
        (await Sell()).Id.Should().Be(sold.Id);
        (await OnHandAsync(medicine)).Should().Be(70);
    }

    [Fact] // US-06-14-AC2, AC5 (CS-10, CS-11): the server dies before the commit, and the client retries
    public async Task A_lost_connection_is_repaired_by_a_retry()
    {
        var (drawer, medicine, key) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(100), CashDrawer.NewKey());

        await Pharmacy.DuringAsync("sales.payments", Faults.ConnectionLost, () => Pharmacy.RefusedAsync(500, "COMMON.INTERNAL_ERROR", () => drawer.SellAsync(10, [Line(medicine)], key: key)), atCommit: true);

        Completed(await drawer.SellAsync(10, [Line(medicine)], key: key));
        (await OnHandAsync(medicine)).Should().Be(90);
    }

    [Theory] // US-06-14-AC6 (FR-06-037)
    [InlineData(2, 201)]
    [InlineData(3, 503)]
    public async Task A_deadlock_is_retried_twice(int deadlocks, int status)
    {
        var (drawer, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(100));

        await Pharmacy.DuringAsync("sales.sales", Faults.Deadlock(deadlocks), async () =>
        {
            var sale = await drawer.SellAsync(10, [Line(medicine)]);
            sale.Status.Should().Be(status, sale.Text);
            sale.Code.Should().Be(status == 503 ? "COMMON.TRANSIENT_CONFLICT" : null);
        });

        (await OnHandAsync(medicine)).Should().Be(status == 201 ? 90 : 100);
    }

    [Fact] // US-06-14-AC6, INT-C-04
    public async Task Stock_that_stays_locked_gives_up_after_three_seconds()
    {
        var (drawer, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(100));

        await Db.TransactAsync(async s =>
        {
            await s.ExecuteAsync("SELECT 1 FROM inventory.batch_balances WHERE medicine_id = @m FOR UPDATE", ("m", medicine));
            await Pharmacy.RefusedAsync(503, "COMMON.LOCK_TIMEOUT", () => drawer.SellAsync(10, [Line(medicine)]));
            return Result.Success();
        });

        await drawer.SoldAsync(10, Line(medicine));
    }

    [Fact] // SPEC-06 §13 edge case 7, INT-C-07, TS-06-057: every sale is in the count or refused
    public async Task Sales_and_the_close_of_the_session_never_mix()
    {
        var (drawer, medicine) = (await Pharmacy.DrawerAsync(), await Pharmacy.InStockAsync(1000));
        await drawer.SoldAsync(10, Line(medicine));

        var sales = Enumerable.Range(0, 12).Select(_ => drawer.SellAsync(10, [Line(medicine)])).ToList();
        await Task.WhenAny(sales);
        var closed = await drawer.CloseAsync(0, "Counted while others were selling");
        var answers = await Task.WhenAll(sales);

        closed.Status.Should().Be(200, closed.Text);
        answers.Should().OnlyContain(a => a.Status == 201 || (a.Status == 409 && a.Code == "SALES.CASH_SESSION_NOT_OPEN"));
        var expected = 10m * (1 + answers.Count(a => a.Status == 201));
        closed["closing"].GetProperty("expectedCash").GetDecimal().Should().Be(expected);
        (await drawer.LedgerSumAsync()).Should().Be(expected);
    }

    [Fact] // US-06-12-AC7, US-06-14-AC5, TS-06-089, NFR-06-006: AssertSalesAsync compares the counter with the number of sales
    public async Task Refused_sales_between_others_leave_no_gap_in_the_numbers()
    {
        var drawers = await DrawersAsync(6);
        var medicine = await Pharmacy.InStockAsync(1000);

        var answers = new List<ApiResponse>();
        for (var round = 0; round < 6; round++)
        {
            answers.AddRange(await Task.WhenAll(drawers.Select((d, i) => d.SellAsync(10, [Line(medicine)], [Cash((i + round) % 3 == 0 ? 9 : 10)]))));
        }

        var numbers = answers.Where(a => a.Status == 201).Select(a => a.Number()).Order().ToList();
        numbers.Should().HaveCount(24);
        numbers.Should().Equal(Enumerable.Range(numbers[0], 24));
    }

    [Fact] // NFR-06-003 in small: the real figure is measured with PERFORMANCE-TEST-PLAN PT-04
    public async Task A_sale_is_fast()
    {
        var drawer = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var lines = new List<object>();
        for (var i = 0; i < 5; i++)
        {
            lines.Add(Line(await Pharmacy.InStockAsync(1000)));
        }

        await drawer.SoldAsync(50, [.. lines]);
        var times = new List<double>();
        for (var i = 0; i < 20; i++)
        {
            var watch = Stopwatch.StartNew();
            await drawer.SoldAsync(50, [.. lines]);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }

        times.Sort();
        output.WriteLine($"Sale of 5 lines: median {times[10]:F0} ms, slowest {times[^1]:F0} ms");
        times[10].Should().BeLessThan(800);
    }
}
