using FluentAssertions;
using Pharmacy.Modules.Inventory.Contracts;
using static Pharmacy.IntegrationTests.StockData;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// CS-01: real parallel transactions never sell more than there is, never deadlock and never lose stock. At most 20 run at a
/// time, because all test classes share the connections of one PostgreSQL server.
/// </summary>
public sealed class InventoryConcurrencyTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private Task<long> SoldAsync(Guid medicine)
        => Pharmacy.ScalarAsync<long>("SELECT COALESCE(-sum(quantity_delta), 0) FROM inventory.stock_movements WHERE medicine_id = @m AND type = 'Sale'", ("m", medicine));

    [Fact] // US-04-04-AC6, TS-04-026, TS-04-027, SAC-04-02: 50 times the last unit, 20 buyers each, 1,000 transactions
    public async Task The_last_unit_is_sold_exactly_once()
    {
        var context = await Pharmacy.StockContextAsync();
        foreach (var medicine in await Pharmacy.MedicinesAsync(50))
        {
            var batch = await Pharmacy.BatchAsync(medicine, 1);

            var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Pharmacy.SellAsync(context, Line(medicine, 1))));

            results.Count(r => r.Failure is null).Should().Be(1);
            results.Where(r => r.Failure is not null).Should().OnlyContain(r => r.Failure!.Code == "INVENTORY.INSUFFICIENT_STOCK");
            (await Pharmacy.BalanceAsync(batch)).Should().Be((0, 0, 2L, "Depleted"));
        }
    }

    [Fact] // US-04-04-AC7, INT-C-03, NFR-04-005: many cashiers, few batches, lines in opposite order, until everything is sold
    public async Task A_rush_sells_exactly_the_stock_without_a_deadlock()
    {
        const int cashiers = 20, stockPerBatch = 40;
        var context = await Pharmacy.StockContextAsync();
        var medicines = await Pharmacy.MedicinesAsync(3);
        foreach (var medicine in medicines)
        {
            for (var i = 0; i < 3; i++)
            {
                await Pharmacy.BatchAsync(medicine, stockPerBatch, context.BusinessDate.AddDays(100 - i));
            }
        }

        var sold = await Task.WhenAll(Enumerable.Range(0, cashiers).Select(async cashier =>
        {
            var random = new Random(cashier);
            var sales = new List<AllocationResult>();
            while (true)
            {
                var order = cashier % 2 == 0 ? medicines : medicines.Reverse();
                var sale = await Pharmacy.SellAsync(context, [.. order.Select((m, i) => Line(m, random.Next(1, 4), key: $"L{i}"))]);
                if (sale.Failure is { } failure)
                {
                    failure.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
                    return sales;
                }

                sales.Add(sale);
            }
        }));

        foreach (var medicine in medicines)
        {
            var quantity = sold.SelectMany(s => s).SelectMany(s => s.Lines).Where(l => l.MedicineId == medicine).SelectMany(l => l.Batches).Sum(b => b.Quantity);
            (await SoldAsync(medicine)).Should().Be(quantity).And.BeLessThanOrEqualTo(3 * stockPerBatch);
            (await Pharmacy.ScalarAsync<long>("SELECT sum(on_hand) FROM inventory.batch_balances WHERE medicine_id = @m", ("m", medicine))).Should().Be((3 * stockPerBatch) - quantity);
        }

        sold.Sum(s => s.Count).Should().BeGreaterThan(30);
    }

    [Fact] // INT-C-02: 20 buyers for 10 units spread over 5 batches
    public async Task Everything_is_sold_when_there_are_more_buyers_than_units()
    {
        var context = await Pharmacy.StockContextAsync();
        var medicine = (await Pharmacy.MedicinesAsync(1))[0];
        for (var i = 0; i < 5; i++)
        {
            await Pharmacy.BatchAsync(medicine, 2, context.BusinessDate.AddDays(50 + i));
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Pharmacy.SellAsync(context, Line(medicine, 1))));

        results.Count(r => r.Failure is null).Should().Be(10, "nobody is refused while there is stock");
        (await SoldAsync(medicine)).Should().Be(10);
    }
}
