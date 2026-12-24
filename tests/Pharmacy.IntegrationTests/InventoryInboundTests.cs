using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Inventory.Contracts;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>US-04-03: stock that arrives and stock that goes back, through the contract other modules use.</summary>
public sealed class InventoryInboundTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private static readonly DateOnly Expiry = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(1);

    private IInventoryLedger Ledger => Pharmacy.Factory.Services.GetRequiredService<IInventoryLedger>();

    /// <summary>A line of the default test medicine (24 tablets in a pack).</summary>
    private static InboundLine Line(Guid medicine, string number = "B100", int quantity = 60, decimal cost = 12.5m, DateOnly? expiry = null, Guid? supplier = null, int packSize = 24)
        => new(Guid.NewGuid(), medicine, packSize, number, expiry ?? Expiry, cost, quantity, supplier);

    /// <summary>Posts a receipt as Procurement does; a failure rolls the transaction back.</summary>
    private async Task<InboundResult> ReceiveAsync(params InboundLine[] lines)
    {
        var context = await Ledger.PrepareAsync(Pharmacy.OrganizationId, Pharmacy.BranchId, Pharmacy.OwnerId, "test", CancellationToken.None);
        InboundResult? received = null;
        await Db.TransactAsync(async s =>
        {
            received = await Ledger.ReceiveAsync(s.Transaction!, context, Guid.NewGuid(), lines, s.Ct);
            return received.Failure is null ? Result.Success() : Result.Failure(new Error(received.Failure.Code, "", ErrorKind.Conflict));
        });
        return received!;
    }

    private async Task<StockFailure?> MoveAsync(Func<System.Data.Common.DbTransaction, StockContext, Task<StockFailure?>> move)
    {
        var context = await Pharmacy.StockContextAsync();
        StockFailure? failure = null;
        await Db.TransactAsync(async s =>
        {
            failure = await move(s.Transaction!, context);
            return failure is null ? Result.Success() : Result.Failure(new Error(failure.Code, "", ErrorKind.Conflict));
        });
        return failure;
    }

    private Task<StockFailure?> ReturnAsync(StockReturn type, Guid batch, int quantity)
        => MoveAsync((transaction, context) => Ledger.ReturnAsync(transaction, context, type, Guid.NewGuid(), [new(batch, quantity, Guid.NewGuid())], CancellationToken.None));

    private Task<StockFailure?> IssueAsync(StockIssue type, params (Guid Batch, int Quantity)[] lines)
        => MoveAsync((transaction, context) => Ledger.IssueAsync(transaction, context, type, Guid.NewGuid(), [.. lines.Select(l => new BatchQuantity(l.Batch, l.Quantity, Guid.NewGuid()))], CancellationToken.None));

    private Task<long> BatchCountAsync(Guid medicine) => Pharmacy.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE medicine_id = @m", ("m", medicine));

    [Fact] // US-04-03-AC1, AC2, TS-04-014, TS-04-015
    public async Task A_new_batch_is_created_and_the_same_one_is_increased_later()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        var supplier = Guid.NewGuid();

        var first = await ReceiveAsync(Line(medicine, " b100 ", 60, supplier: supplier));
        first.Failure.Should().BeNull();
        var second = await ReceiveAsync(Line(medicine, "B100", 40, 12.5000m, supplier: supplier));

        second.BatchIds.Should().Equal(first.BatchIds);
        (await Pharmacy.BalanceAsync(first.BatchIds[0])).Should().Be((100, 0, 2L, "Active"));
        (await Pharmacy.ScalarAsync<string>("SELECT batch_number FROM inventory.batches WHERE id = @id", ("id", first.BatchIds[0]))).Should().Be("B100");
    }

    [Fact] // US-04-03-AC3, TS-04-016
    public async Task Another_cost_or_supplier_is_another_batch_and_two_lines_may_share_one()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;

        var received = await ReceiveAsync(Line(medicine, quantity: 1), Line(medicine, quantity: 2, cost: 13), Line(medicine, quantity: 3, supplier: Guid.NewGuid()), Line(medicine, quantity: 4));

        received.BatchIds.Distinct().Should().HaveCount(3);
        received.BatchIds[3].Should().Be(received.BatchIds[0]);
        (await Pharmacy.BalanceAsync(received.BatchIds[0])).Should().Be((5, 0, 2L, "Active"));
    }

    [Fact] // US-04-03-AC4, TS-04-017, VR-04-006
    public async Task A_known_number_with_another_expiry_date_is_refused()
    {
        var medicine = (await Pharmacy.MedicineAsync()).Id;
        await ReceiveAsync(Line(medicine));

        var refused = await ReceiveAsync(Line(medicine, "NEW"), Line(medicine, "b100", expiry: Expiry.AddMonths(1)));
        refused.Failure!.Code.Should().Be("INVENTORY.BATCH_EXPIRY_MISMATCH");
        refused.Failure.Kind.Should().Be(StockFailureKind.Unprocessable);
        refused.BatchIds.Should().BeEmpty();
        (await ReceiveAsync(Line(medicine, "TWO"), Line(medicine, "TWO", expiry: Expiry.AddMonths(1)))).Failure!.Code.Should().Be("INVENTORY.BATCH_EXPIRY_MISMATCH", "also within one receipt");

        (await BatchCountAsync(medicine)).Should().Be(1, "nothing of a refused receipt stays");
        (await ReceiveAsync(Line((await Pharmacy.MedicineAsync()).Id, expiry: Expiry.AddMonths(1)))).Failure.Should().BeNull("the number belongs to one medicine");
    }

    [Fact] // VR-04-001 … VR-04-004
    public async Task Every_invalid_field_is_reported()
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var refused = await ReceiveAsync(Line(Guid.NewGuid()), Line(Guid.NewGuid(), "no spaces", 0, -1, today), Line(Guid.NewGuid(), "", 1_000_001, 1.00001m, today.AddYears(15).AddDays(1)));

        refused.Failure!.Kind.Should().Be(StockFailureKind.Validation);
        refused.Failure.FieldErrors!.SelectMany(e => e.Value.Select(code => (e.Key, code))).Should().BeEquivalentTo(Enumerable.Range(1, 2).SelectMany(i => new[]
        {
            ($"lines[{i}].batchNumber", "INVENTORY.BATCH_NUMBER_INVALID"), ($"lines[{i}].expiryDate", "INVENTORY.EXPIRY_DATE_INVALID"),
            ($"lines[{i}].unitCost", "INVENTORY.UNIT_COST_INVALID"), ($"lines[{i}].quantity", "INVENTORY.INVALID_QUANTITY"),
        }));
    }

    [Fact] // US-04-03-AC7, TS-04-020, VR-04-007
    public async Task Inactive_and_unknown_medicines_and_a_stale_pack_size_are_refused()
    {
        var medicine = await Pharmacy.MedicineAsync();
        (await ReceiveAsync(Line(medicine.Id, packSize: 20))).Failure!.Code.Should().Be("INVENTORY.PACK_SIZE_CHANGED");
        (await ReceiveAsync(Line(Guid.NewGuid()))).Failure!.Kind.Should().Be(StockFailureKind.NotFound);

        (await Pharmacy.Owner.PostAsync($"{Medicines}/{medicine.Id}/deactivate", new { reason = "Withdrawn" })).Status.Should().Be(200);
        (await ReceiveAsync(Line(medicine.Id))).Failure!.Code.Should().Be("INVENTORY.MEDICINE_INACTIVE");
        (await BatchCountAsync(medicine.Id)).Should().Be(0);
    }

    [Fact] // US-04-03 edge case, TS-04-020: the same receipts in opposite order, at the same moment
    public async Task Parallel_receipts_share_one_batch_and_never_block_each_other()
    {
        var medicines = new[] { (await Pharmacy.MedicineAsync()).Id, (await Pharmacy.MedicineAsync()).Id, (await Pharmacy.MedicineAsync()).Id };

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => ReceiveAsync([.. (i % 2 == 0 ? medicines : medicines.Reverse()).Select(m => Line(m, quantity: 1))])));

        results.Should().OnlyContain(r => r.Failure == null);
        foreach (var medicine in medicines)
        {
            (await BatchCountAsync(medicine)).Should().Be(1);
            (await Pharmacy.ScalarAsync<int>("SELECT on_hand FROM inventory.batch_balances WHERE medicine_id = @m", ("m", medicine))).Should().Be(20);
        }
    }

    [Fact] // BR-03-006: the pack size cannot change between the calculation of a quantity and its posting
    public async Task A_pack_size_change_waits_for_a_running_receipt_and_is_then_refused()
    {
        var medicine = await Pharmacy.MedicineAsync();
        var batch = (await ReceiveAsync(Line(medicine.Id, quantity: 5))).BatchIds[0];
        await IssueAsync(StockIssue.Sale, (batch, 5));
        var context = await Pharmacy.StockContextAsync();
        Task<ApiResponse>? change = null;

        await Db.TransactAsync(async s =>
        {
            (await Ledger.ReturnAsync(s.Transaction!, context, StockReturn.SaleVoid, Guid.NewGuid(), [new(batch, 5, Guid.NewGuid())], s.Ct)).Should().BeNull();
            change = Pharmacy.Owner.PutAsync($"{Medicines}/{medicine.Id}", medicine.UpdateRequest(new { packSize = 10 }), medicine.ETag);
            await WaitForBlockedStatementAsync();
            return Result.Success();
        });

        (await change!).Code.Should().Be("CATALOG.PACK_SIZE_CHANGE_BLOCKED");
    }

    /// <summary>Returns when another connection of this database waits for a lock.</summary>
    private async Task WaitForBlockedStatementAsync()
    {
        for (var i = 0; i < 1000 && !await Pharmacy.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock')"); i++)
        {
        }
    }

    [Fact] // SPEC-03 §8.1: the catalog sees the real stock
    public async Task The_catalog_refuses_to_change_a_medicine_in_stock()
    {
        var medicine = await Pharmacy.MedicineAsync();
        var batch = (await ReceiveAsync(Line(medicine.Id, quantity: 5))).BatchIds[0];

        (await Pharmacy.Owner.PutAsync($"{Medicines}/{medicine.Id}", medicine.UpdateRequest(new { packSize = 10 }), medicine.ETag)).Code.Should().Be("CATALOG.PACK_SIZE_CHANGE_BLOCKED");
        (await Pharmacy.Owner.PostAsync($"{Medicines}/{medicine.Id}/deactivate", new { reason = "test" })).Code.Should().Be("CATALOG.MEDICINE_HAS_STOCK");
        (await Pharmacy.Owner.DeleteAsync($"{Medicines}/{medicine.Id}")).Code.Should().Be("CATALOG.MEDICINE_IN_USE");

        await IssueAsync(StockIssue.Sale, (batch, 5));
        (await Pharmacy.Owner.PutAsync($"{Medicines}/{medicine.Id}", medicine.UpdateRequest(new { packSize = 10 }), medicine.ETag)).Status.Should().Be(200);
    }

    [Theory] // US-04-03-AC6, TS-04-019, E-08, BR-04-032
    [InlineData(0, false, "Expired")]
    [InlineData(100, true, "Quarantined")]
    public async Task A_return_to_the_shelf_needs_a_sellable_batch_and_a_void_does_not(int daysToExpiry, bool quarantined, string reason)
    {
        var today = (await Pharmacy.StockContextAsync()).BusinessDate;
        var batch = await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 5, today.AddDays(daysToExpiry), quarantined: quarantined);

        var refused = await ReturnAsync(StockReturn.SalesReturn, batch, 2);
        (refused!.Code, refused.Extensions!["reason"]).Should().Be(("INVENTORY.BATCH_NOT_SELLABLE", reason));
        (await Pharmacy.BalanceAsync(batch)).Should().Be((5, 0, 1L, reason));

        (await ReturnAsync(StockReturn.SaleVoid, batch, 2)).Should().BeNull();
        (await Pharmacy.BalanceAsync(batch)).Should().Be((7, 0, 2L, reason), "it is back but still not for sale");
    }

    [Fact] // US-04-03 error scenarios; FR-05-023: a consumed receipt cannot be reversed
    public async Task Returns_and_reversals_use_known_batches_with_enough_stock()
    {
        var batch = (await ReceiveAsync(Line((await Pharmacy.MedicineAsync()).Id, quantity: 10))).BatchIds[0];
        var foreign = await Pharmacy.BatchAsync((await Pharmacy.MedicineAsync()).Id, 5, branch: Pharmacy.OtherBranchId);

        (await ReturnAsync(StockReturn.SalesReturn, foreign, 1))!.Kind.Should().Be(StockFailureKind.NotFound);
        (await IssueAsync(StockIssue.Sale, (foreign, 1)))!.Kind.Should().Be(StockFailureKind.NotFound);
        (await IssueAsync(StockIssue.Sale, (batch, 3))).Should().BeNull();
        (await IssueAsync(StockIssue.ReceiptReversal, (batch, 10)))!.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
        (await ReturnAsync(StockReturn.SalesReturn, batch, 3)).Should().BeNull();
        (await IssueAsync(StockIssue.ReceiptReversal, (batch, 10))).Should().BeNull();
        (await Pharmacy.BalanceAsync(batch)).Should().Be((0, 0, 4L, "Depleted"));
    }
}
