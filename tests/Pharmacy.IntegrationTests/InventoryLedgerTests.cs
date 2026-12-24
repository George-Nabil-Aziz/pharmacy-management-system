using FluentAssertions;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-02: the ledger, its balances and what the database refuses.</summary>
public sealed class InventoryLedgerTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    /// <summary>Posts one document in its own transaction, as a caller does.</summary>
    private async Task<Result> PostAsync(Guid document, params Posting[] postings)
    {
        var context = await Pharmacy.StockContextAsync();
        return await Db.TransactAsync(async s =>
        {
            var stock = await StockLedger.LockAsync(s, context, [.. postings.Select(p => p.BatchId)]);
            return await StockLedger.PostAsync(s, context, stock, document, postings) is { } error ? Result.Failure(error) : Result.Success();
        });
    }

    [Fact] // US-04-02-AC1, TS-04-007
    public async Task A_movement_and_the_balance_are_written_together()
    {
        var medicine = await Pharmacy.MedicineAsync();
        var batch = await Pharmacy.BatchAsync(medicine.Id, 10);
        var (document, line, context) = (Guid.NewGuid(), Guid.NewGuid(), await Pharmacy.StockContextAsync());

        (await PostAsync(document, new Posting(batch, MovementType.Sale, 3, line))).IsSuccess.Should().BeTrue();

        (await Pharmacy.BalanceAsync(batch)).Should().Be((7, 0, 2L, "Active"));
        await using var s = await Db.OpenAsync();
        (await s.QueryAsync("SELECT * FROM inventory.stock_movements WHERE source_document_id = @d", r => new
        {
            Type = r.Get<string>("type"), Delta = r.Get<int>("quantity_delta"), Balance = r.Get<int>("balance_after"), Sequence = r.Get<long>("batch_sequence"), Cost = r.Get<decimal>("unit_cost"),
            Date = r.Get<DateOnly>("business_date"), Source = r.Get<string>("source_document_type"), Line = r.Get<Guid>("source_line_id"), User = r.Get<Guid>("user_id"),
            Correlation = r.Get<string>("correlation_id"), Medicine = r.Get<Guid>("medicine_id"), Branch = r.Get<Guid>("branch_id"),
        }, ("d", document))).Should().Equal(new
        {
            Type = (string?)"Sale", Delta = -3, Balance = 7, Sequence = 2L, Cost = 12.5m, Date = context.BusinessDate, Source = (string?)"Sale", Line = line, User = Pharmacy.OwnerId,
            Correlation = (string?)"test", Medicine = medicine.Id, Branch = Pharmacy.BranchId,
        });
    }

    [Fact] // US-04-02 edge case, US-04-01-AC3
    public async Task Several_movements_of_one_document_chain_and_the_status_follows_the_balance()
    {
        var medicine = await Pharmacy.MedicineAsync();
        var (first, second) = (await Pharmacy.BatchAsync(medicine.Id, 5), await Pharmacy.BatchAsync(medicine.Id, 4));

        await PostAsync(Guid.NewGuid(), new(first, MovementType.Sale, 2, null), new(second, MovementType.Sale, 1, null), new(first, MovementType.Sale, 3, null));
        (await Pharmacy.BalanceAsync(first)).Should().Be((0, 0, 3L, "Depleted"));
        (await Pharmacy.BalanceAsync(second)).Should().Be((3, 0, 2L, "Active"));

        await PostAsync(Guid.NewGuid(), new Posting(first, MovementType.SaleVoid, 5, null));
        (await Pharmacy.BalanceAsync(first)).Should().Be((5, 0, 4L, "Active"));
    }

    [Theory] // US-04-02-AC2, AC3, TS-04-008, TS-04-009
    [InlineData(2, 0, "INVENTORY.INSUFFICIENT_STOCK")]
    [InlineData(10, 8, "INVENTORY.RESERVATION_CONFLICT")]
    public async Task A_refused_movement_leaves_nothing_of_the_document(int onHand, int reserved, string code)
    {
        var medicine = await Pharmacy.MedicineAsync();
        var (enough, scarce) = (await Pharmacy.BatchAsync(medicine.Id, 50), await Pharmacy.BatchAsync(medicine.Id, onHand, reserved: reserved));
        var document = Guid.NewGuid();

        (await PostAsync(document, new(enough, MovementType.AdjustmentDecrease, 3, null), new(scarce, MovementType.AdjustmentDecrease, 3, null))).Error!.Code.Should().Be(code);

        (await Pharmacy.BalanceAsync(enough)).OnHand.Should().Be(50);
        (await Pharmacy.BalanceAsync(scarce)).Should().Be((onHand, reserved, 1L, "Active"));
        (await Pharmacy.MovementCountAsync(document)).Should().Be(0);
    }

    [Fact] // US-04-02-AC4, TS-04-010, BR-G-25
    public async Task Movements_cannot_be_changed_or_deleted()
    {
        await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 1);
        foreach (var sql in new[] { "UPDATE inventory.stock_movements SET quantity_delta = 2", "DELETE FROM inventory.stock_movements", "TRUNCATE inventory.stock_movements" })
        {
            await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync(sql)).Should().ThrowAsync<PostgresException>().WithMessage("*append-only*");
        }
    }

    [Theory] // FR-04-002, BR-G-08: the last guard when code forgets a check
    [InlineData("on_hand = -1", "ck_batch_balances_on_hand_nonneg")]
    [InlineData("reserved = -1", "ck_batch_balances_reserved_nonneg")]
    [InlineData("reserved = 2", "ck_batch_balances_reserved_le_on_hand")]
    [InlineData("medicine_id = gen_random_uuid()", "fk_batch_balances_batch")]
    public async Task The_database_refuses_an_impossible_balance(string change, string constraint)
    {
        var batch = await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 1);

        var refused = await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync($"UPDATE inventory.batch_balances SET {change} WHERE batch_id = @id", ("id", batch))).Should().ThrowAsync<PostgresException>();
        refused.Which.ConstraintName.Should().Be(constraint);
    }

    [Fact] // US-04-02-AC6, TS-04-012
    public async Task Posting_to_a_batch_that_was_not_locked_is_a_programming_error()
    {
        var medicine = await Pharmacy.MedicineAsync();
        var (locked, other) = (await Pharmacy.BatchAsync(medicine.Id, 5), await Pharmacy.BatchAsync(medicine.Id, 5));
        var context = await Pharmacy.StockContextAsync();
        await Db.TransactAsync(async s =>
        {
            var stock = await StockLedger.LockAsync(s, context, [locked]);
            await FluentActions.Awaiting(() => StockLedger.PostAsync(s, context, stock, Guid.NewGuid(), [new(other, MovementType.Sale, 1, null)])).Should().ThrowAsync<InvalidOperationException>();
            return Result.Success();
        });
    }

    [Fact] // BR-04-007: the balance a transaction waited for is the committed one
    public async Task Parallel_movements_of_a_batch_are_serialized()
    {
        var batch = await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 100);

        var results = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ => PostAsync(Guid.NewGuid(), new Posting(batch, MovementType.Sale, 3, null))));

        results.Count(r => r.IsSuccess).Should().Be(33);
        (await Pharmacy.BalanceAsync(batch)).Should().Be((1, 0, 34L, "Active"));
    }
}
