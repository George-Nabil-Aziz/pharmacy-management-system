using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;

namespace Pharmacy.IntegrationTests;

/// <summary>The ledger itself (BR-05-022, BR-05-025); the documents that write to it have their own tests.</summary>
public sealed class SupplierLedgerTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static readonly DateOnly Day = new(2026, 11, 1);

    private Db Db => pharmacy.Factory.Services.GetRequiredService<Db>();

    private async Task<Guid> SupplierAsync()
        => (await pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = $"Supplier {Guid.NewGuid():N}" })).Id;

    private Task<Result> AppendAsync(Guid supplier, LedgerEntryType type, decimal amount, Guid? branch = null, Guid? document = null)
    {
        var opening = type == LedgerEntryType.OpeningBalance;
        var actor = new Actor(pharmacy.OwnerId, pharmacy.OrganizationId, Guid.NewGuid(), "Test", new HashSet<string>(), new HashSet<string>(), true, [], false, "test");
        return Db.TransactAsync(async s =>
        {
            await SupplierLedger.AppendAsync(s, actor, new(branch ?? pharmacy.BranchId, supplier, type, amount, opening ? null : "Test", opening ? null : document ?? Guid.NewGuid(), "N-1", Day, DateTimeOffset.UtcNow));
            return Result.Success();
        });
    }

    private async Task<decimal> BalanceAsync(Guid supplier, Guid? branch = null)
    {
        await using var s = await Db.OpenAsync();
        return await SupplierLedger.BalanceAsync(s, pharmacy.OrganizationId, supplier, branch);
    }

    [Fact] // BR-05-025
    public async Task Each_type_of_entry_moves_the_balance_in_its_direction()
    {
        var supplier = await SupplierAsync();
        foreach (var (type, amount, balance) in new[]
        {
            (LedgerEntryType.OpeningBalance, 1000m, 1000m), (LedgerEntryType.Invoice, 342m, 1342m), (LedgerEntryType.Payment, 200m, 1142m),
            (LedgerEntryType.PaymentReversal, 200m, 1342m), (LedgerEntryType.DebitNote, 42m, 1300m), (LedgerEntryType.InvoiceCancellation, 300m, 1000m),
        })
        {
            await AppendAsync(supplier, type, amount);
            (await BalanceAsync(supplier)).Should().Be(balance, type.ToString());
        }

        await AppendAsync(supplier, LedgerEntryType.OpeningBalance, -50m, pharmacy.OtherBranchId);
        (await BalanceAsync(supplier)).Should().Be(950m);
        (await BalanceAsync(supplier, pharmacy.OtherBranchId)).Should().Be(-50m);
    }

    [Fact] // BR-05-022
    public async Task Entries_cannot_be_changed_deleted_or_written_twice_for_a_document()
    {
        var (supplier, document) = (await SupplierAsync(), Guid.NewGuid());
        await AppendAsync(supplier, LedgerEntryType.Invoice, 10m, document: document);

        foreach (var sql in new[] { "UPDATE procurement.supplier_ledger_entries SET credit = 1 WHERE supplier_id = @s", "DELETE FROM procurement.supplier_ledger_entries WHERE supplier_id = @s" })
        {
            await FluentActions.Awaiting(() => pharmacy.ExecuteAsync(sql, ("s", supplier))).Should().ThrowAsync<PostgresException>().WithMessage("*append-only*");
        }

        await FluentActions.Awaiting(() => AppendAsync(supplier, LedgerEntryType.Invoice, 10m, document: document)).Should().ThrowAsync<PostgresException>();
        await FluentActions.Awaiting(() => AppendAsync(supplier, LedgerEntryType.Payment, -1m)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        (await BalanceAsync(supplier)).Should().Be(10m);
    }
}
