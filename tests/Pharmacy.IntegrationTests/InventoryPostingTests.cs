using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;
using Pharmacy.Modules.Organization.Contracts;
using static Pharmacy.IntegrationTests.StockData;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// US-04-06: one transaction for everything, at most once per key. The operations here are what a goods receipt and a sale
/// of another module do; the posting endpoints of this module are tested the same way in their own classes.
/// </summary>
public sealed class InventoryPostingTests(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    private sealed record Posted(string Number, IReadOnlyList<Guid> Batches);

    private static readonly string[] WrittenByReceipt =
        ["platform.idempotency_records", "inventory.batches", "inventory.batch_balances", "inventory.stock_movements", "platform.audit_logs", "org.document_sequences"];

    private T Service<T>()
        where T : notnull => Pharmacy.Factory.Services.GetRequiredService<T>();

    private IdempotentRequest Request(Guid? key = null, byte hash = 1) => new(Pharmacy.OrganizationId, Pharmacy.OwnerId, key ?? Guid.NewGuid(), "POST /test", [hash]);

    /// <summary>Receives 10 of each medicine and sells 1 of the first, with audit and document number: every kind of stock write in one transaction.</summary>
    private async Task<Result<Posted>> PostAsync(IdempotentRequest request, params Guid[] medicines)
    {
        var context = await Pharmacy.StockContextAsync();
        var actor = Pharmacy.OwnerActor();
        return await Db.TransactOnceAsync(request, async s =>
        {
            var document = Guid.NewGuid();
            var received = await Service<IInventoryLedger>().ReceiveAsync(s.Transaction!, context, document,
                [.. medicines.Select(m => new InboundLine(Guid.NewGuid(), m, 24, "R1", context.BusinessDate.AddDays(300), 2, 10, null))], s.Ct);
            var failure = received.Failure ?? await Service<IInventoryLedger>().IssueAsync(s.Transaction!, context, StockIssue.ReceiptReversal, document, [new(received.BatchIds[0], 1, Guid.NewGuid())], s.Ct);
            if (failure is not null)
            {
                return Result<Posted>.Failure(new Error(failure.Code, failure.Message, ErrorKind.Conflict));
            }

            await s.AuditAsync(actor, "PROCUREMENT.RECEIPT_POSTED", "GoodsReceipt", document);
            var number = await Service<IDocumentNumbers>().NextAsync(s.Transaction!, context.OrganizationId, context.BranchId, context.BranchCode, "GRN", context.BusinessDate.Year, s.Ct);
            return Result<Posted>.Success(new Posted(number, received.BatchIds));
        });
    }

    private Task<int> OnHandAsync(Guid medicine) => Pharmacy.ScalarAsync<int>("SELECT COALESCE(sum(on_hand), 0)::integer FROM inventory.batch_balances WHERE medicine_id = @m", ("m", medicine));

    [Fact] // US-04-06-AC1, TS-04-039 (CS-10)
    public async Task A_failure_at_any_write_leaves_no_trace_and_the_same_key_succeeds_later()
    {
        Guid[] medicines = [.. await Pharmacy.MedicinesAsync(3)];
        var request = Request();

        await Pharmacy.AssertNoTraceAsync(WrittenByReceipt, () => PostAsync(request, medicines));

        var posted = await PostAsync(request, medicines);
        posted.IsSuccess.Should().BeTrue();
        request.Replayed.Should().BeFalse();
        (await OnHandAsync(medicines[0])).Should().Be(9);
        var next = await PostAsync(Request(), medicines);
        int Number(Result<Posted> p) => int.Parse(p.Value!.Number.Split('-')[^1], System.Globalization.CultureInfo.InvariantCulture);
        Number(next).Should().Be(Number(posted) + 1, "the failed attempts used no number");
    }

    [Fact] // US-04-06-AC2, TS-04-040 (CS-10, CS-11)
    public async Task A_lost_connection_before_the_commit_is_repaired_by_a_retry()
    {
        var medicine = (await Pharmacy.MedicinesAsync(1))[0];
        var request = Request();

        await Pharmacy.DuringAsync("inventory.stock_movements", Faults.ConnectionLost, () => FluentActions.Awaiting(() => PostAsync(request, medicine)).Should().ThrowAsync<NpgsqlException>(), atCommit: true);
        (await OnHandAsync(medicine)).Should().Be(0);

        (await PostAsync(request, medicine)).IsSuccess.Should().BeTrue();
        (await OnHandAsync(medicine)).Should().Be(9);
    }

    [Fact] // US-04-06-AC3, AC4, AC5, TS-04-041 … TS-04-043 (CS-11)
    public async Task The_same_request_posts_once_also_when_it_arrives_twenty_times_at_once()
    {
        var medicine = (await Pharmacy.MedicinesAsync(1))[0];
        var key = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => PostAsync(Request(key), medicine)));
        var later = await PostAsync(Request(key), medicine);

        results.Append(later).Select(r => r.Value!.Number).Distinct().Should().ContainSingle();
        (await OnHandAsync(medicine)).Should().Be(9);
        (await PostAsync(Request(key, hash: 2), medicine)).Error!.Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REUSED");
    }

    [Fact] // US-04-06-AC7, TS-04-045
    public async Task A_balance_that_stays_locked_gives_up_after_three_seconds()
    {
        var context = await Pharmacy.StockContextAsync();
        var medicine = (await Pharmacy.MedicinesAsync(1))[0];
        var batch = await Pharmacy.BatchAsync(medicine, 5);

        await Db.TransactAsync(async s =>
        {
            await StockLedger.LockAsync(s, context, [batch]);
            (await FluentActions.Awaiting(() => Pharmacy.SellAsync(context, Line(medicine, 1))).Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.LockNotAvailable);
            return Result.Success();
        });

        (await Pharmacy.BalanceAsync(batch)).OnHand.Should().Be(5);
        (await Pharmacy.SellAsync(context, Line(medicine, 1))).Failure.Should().BeNull();
    }

    [Theory] // US-04-06-AC8, TS-04-046
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task A_deadlock_is_retried_twice(int deadlocks, bool succeeds)
    {
        var medicine = (await Pharmacy.MedicinesAsync(1))[0];
        Result<Posted>? result = null;

        await Pharmacy.DuringAsync("inventory.batches", Faults.Deadlock(deadlocks), async () =>
        {
            var act = FluentActions.Awaiting(async () => result = await PostAsync(Request(), medicine));
            await (succeeds ? act.Should().NotThrowAsync() : (Task)act.Should().ThrowAsync<PostgresException>());
        });

        (result?.IsSuccess ?? false).Should().Be(succeeds);
        (await OnHandAsync(medicine)).Should().Be(succeeds ? 9 : 0);
    }
}
