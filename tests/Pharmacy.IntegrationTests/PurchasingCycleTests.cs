using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>Purchase order, receipt, invoice, payment and return together, all through the API (SAC-05-03, SAC-05-07 to SAC-05-10).</summary>
public sealed class PurchasingCycleTests(TestPharmacy pharmacy) : SupplierInvoiceTest(pharmacy)
{
    private string Branch(string path) => $"/api/v1/branches/{Pharmacy.BranchId}/{path}";

    private Task<ApiResponse> PayAsync(decimal amount, params (Guid, decimal)[] allocations) => Accountant.PostAsync(Branch("supplier-payments"), PayablesData.Payment(Supplier, amount, Today, allocations), key: NewKey());

    /// <summary>Opening balance + buckets − credits = balance = ledger, for the supplier of the test.</summary>
    private async Task<(decimal NotDue, decimal Credits, decimal Balance)> AgingAsync()
    {
        var row = Ok(await Accountant.GetAsync(Branch("supplier-aging?pageSize=100"))).Items().Single(r => r.GetProperty("supplier").GetProperty("id").GetGuid() == Supplier);
        decimal Of(string name) => row.GetProperty(name).GetDecimal();
        (Of("openingBalance") + Of("notDue") + Of("days1To30") + Of("days31To60") + Of("days61To90") + Of("over90") - Of("unappliedCredits")).Should().Be(Of("balance"));
        Of("balance").Should().Be(await BalanceAsync());
        return (Of("notDue"), Of("unappliedCredits"), Of("balance"));
    }

    [Fact]
    public async Task From_the_order_to_the_payment_every_document_changes_the_account_once()
    {
        var order = Ok(await Keeper.PostAsync(Branch("purchase-orders"), new { supplierId = Supplier, lines = new[] { new { medicineId = Taxed, orderedPacks = 5, expectedBonusPacks = 0, expectedUnitCostPerPack = 100 } } }, key: NewKey()), 201);
        Ok(await Keeper.PostAsync(Branch($"purchase-orders/{order.Id}/submit"), null));
        Ok(await Manager.PostAsync(Branch($"purchase-orders/{order.Id}/approve"), null));
        var receipt = Ok(await Keeper.PostAsync(Receipts, new { supplierId = Supplier, supplierDeliveryDate = Date(Today), purchaseOrderId = order.Id, lines = new[] { Line(Taxed, paid: 5, bonus: 0, cost: 100, discount: 0) } }), 201);
        receipt = Ok(await Keeper.PostAsync($"{Receipts}/{receipt.Id}/post", key: NewKey()));
        Ok(await Keeper.GetAsync(Branch($"purchase-orders/{order.Id}")))["status"].GetString().Should().Be("Received");
        (await BalanceAsync()).Should().Be(0, "the receipt alone owes nothing");

        var invoice = await DraftInvoiceAsync(570, Of(receipt, 5));
        Ok(await PostInvoiceAsync(invoice.Id));
        (await AgingAsync()).Should().Be((570m, 0m, 570m));
        (await ReverseAsync(receipt.Id)).Code.Should().Be("PROCUREMENT.RECEIPT_INVOICED");

        var payment = Ok(await PayAsync(600, (invoice.Id, 570)), 201);
        (await ReadInvoiceAsync(invoice.Id))["status"].GetString().Should().Be("Paid");
        (await AgingAsync()).Should().Be((0m, 30m, -30m));
        (await CancelAsync(invoice.Id)).Code.Should().Be("PROCUREMENT.INVOICE_HAS_ALLOCATIONS");

        var batch = Lines(receipt)[0].GetProperty("batchId").GetGuid();
        var back = Ok(await Keeper.PostAsync(Branch("supplier-returns"), new { supplierId = Supplier, reasonCode = "Damaged", lines = new[] { new { medicineId = Taxed, quantity = 10 } } }, key: NewKey()), 201);
        (await Pharmacy.BalanceAsync(batch)).Reserved.Should().Be(10);
        Ok(await Manager.PostAsync(Branch($"supplier-returns/{back.Id}/post"), key: NewKey()));
        (await Pharmacy.BalanceAsync(batch)).Should().Be((40, 0, 2L, "Active"));
        (await AgingAsync()).Should().Be((0m, 130m, -130m));

        Ok(await Manager.PostAsync(Branch($"supplier-payments/{payment.Id}/reverse"), new { reason = "The transfer was refused" }, key: NewKey()));
        (await ReadInvoiceAsync(invoice.Id))["status"].GetString().Should().Be("Posted");
        (await AgingAsync()).Should().Be((570m, 100m, 470m));
        Ok(await CancelAsync(invoice.Id));
        (await AgingAsync()).Should().Be((0m, 100m, -100m));

        (await ReverseAsync(receipt.Id)).Code.Should().Be("PROCUREMENT.RECEIPT_QUANTITY_CONSUMED", "part of it went back to the supplier");
        Ok(await Keeper.GetAsync(Branch($"purchase-orders/{order.Id}")))["status"].GetString().Should().Be("Received");
    }

    [Fact] // US-05-15-AC2, US-05-18: an invoice is either paid or cancelled, never both
    public async Task A_payment_and_a_cancellation_at_the_same_moment_do_not_both_win()
    {
        var receipt = await ReceivedAsync(paid: 50);
        for (var i = 0; i < 12; i++)
        {
            var invoice = await DraftInvoiceAsync(114, Of(receipt, 1));
            Ok(await PostInvoiceAsync(invoice.Id));

            // Each second time the payment has a small lead, so that both orders happen.
            var pay = PayAsync(114, (invoice.Id, 114));
            await Task.Delay(i % 2 * 5);
            var answers = await Task.WhenAll(pay, CancelAsync(invoice.Id));

            var state = await Pharmacy.SupplierInvoiceStateAsync(invoice.Id);
            answers.Should().OnlyContain(a => a.Status < 500);
            (answers[0].Status, answers[1].Status, state.Status).Should().BeOneOf((201, 409, "Paid"), (422, 200, "Cancelled"));
        }

        Ok(await PayAsync(50), 201); // a supplier without anything open is not in the report
        (await AgingAsync()).Should().Be((0m, 50m, -50m));
    }
}
