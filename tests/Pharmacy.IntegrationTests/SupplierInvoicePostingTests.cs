using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-14 and US-05-15: matching, posting and cancelling supplier invoices; US-05-07-AC3. AC4 (another organization) is in OtherOrganizationTests.</summary>
public sealed class SupplierInvoicePostingTests(TestPharmacy pharmacy) : SupplierInvoiceTest(pharmacy)
{
    private static int Number(ApiResponse invoice) => int.Parse(invoice["number"].GetString()!.Split('-')[^1], CultureInfo.InvariantCulture);

    private async Task<(string Type, decimal Debit, decimal Credit, string Number)[]> LedgerAsync(Guid invoice)
    {
        await using var s = await Db.OpenAsync();
        return [.. await s.QueryAsync("SELECT entry_type, debit, credit, document_number FROM procurement.supplier_ledger_entries WHERE source_document_id = @d AND source_document_type = 'SupplierInvoice' ORDER BY seq",
            r => (r.GetString(0), r.GetDecimal(1), r.GetDecimal(2), r.GetString(3)), ("d", invoice))];
    }

    [Fact] // FR-05-039 (3-way): the delivery note already had the higher price, so only the order shows it
    public async Task A_price_above_the_purchase_order_is_flagged_although_the_receipt_has_it_too()
    {
        var orders = $"/api/v1/branches/{Pharmacy.BranchId}/purchase-orders";
        var order = Ok(await Keeper.PostAsync(orders, new { supplierId = Supplier, lines = new[] { new { medicineId = Taxed, orderedPacks = 5, expectedBonusPacks = 0, expectedUnitCostPerPack = 100 } } }, key: NewKey()), 201);
        Ok(await Keeper.PostAsync($"{orders}/{order.Id}/submit", null));
        Ok(await Manager.PostAsync($"{orders}/{order.Id}/approve", null));
        var receipt = Ok(await Keeper.PostAsync(Receipts, new { supplierId = Supplier, supplierDeliveryDate = Date(Today), purchaseOrderId = order.Id, lines = new[] { Line(Taxed, paid: 5, bonus: 0, cost: 103, discount: 0) } }), 201);
        receipt = Ok(await Keeper.PostAsync($"{Receipts}/{receipt.Id}/post", key: NewKey()));

        var draft = await DraftInvoiceAsync(587.10m, Of(receipt, 5, cost: 103));

        (await PostInvoiceAsync(draft.Id)).Code.Should().Be("PROCUREMENT.VARIANCE_APPROVAL_NOT_PERMITTED");
        var line = Lines(Ok(await PostInvoiceAsync(draft.Id, Manager, Reason)))[0];
        (line.GetProperty("receiptUnitCostPerPack").GetDecimal(), line.GetProperty("poUnitCostPerPack").GetDecimal(), line.GetProperty("priceVariancePercent").GetDecimal(), line.GetProperty("isFlagged").GetBoolean())
            .Should().Be((103m, 100m, 3m, true));
    }

    [Fact] // US-05-14-AC1, TS-05-061
    public async Task A_difference_of_exactly_the_tolerance_is_posted_without_approval()
    {
        var receipt = await ReceivedAsync();
        var batch = Lines(receipt)[0].GetProperty("batchId").GetGuid();
        Task<decimal> Cost() => Pharmacy.ScalarAsync<decimal>("SELECT unit_cost FROM inventory.batches WHERE id = @b", ("b", batch));
        var before = await Cost();
        var draft = await DraftInvoiceAsync(349.84m, Of(receipt, 3, 102)); // 306.00 + 42.84, and 1.00 more

        var match = Ok(await Accountant.PostAsync($"{Invoices}/{draft.Id}/match"));
        (match["hasVariance"].GetBoolean(), match["isTotalFlagged"].GetBoolean(), Amount(match, "totalDifference"), Lines(match)[0].GetProperty("priceVariancePercent").GetDecimal()).Should().Be((false, false, 1.00m, 2.00m));
        var posted = Ok(await PostInvoiceAsync(draft.Id, reason: "Not needed for this invoice"));

        posted["number"].GetString().Should().MatchRegex($"^CAI01-SINV-{Today.Year}-[0-9]{{6}}$");
        (posted["status"].GetString(), posted["businessDate"].GetString(), posted["postedBy"].GetGuid(), Amount(posted, "outstandingAmount")).Should().Be(("Posted", Date(Today), Accountant.Id, 348.84m));
        posted["varianceReason"].ValueKind.Should().Be(JsonValueKind.Null, "there was nothing to approve");
        (await LedgerAsync(draft.Id)).Should().Equal(("Invoice", 0m, 348.84m, posted["number"].GetString()!));
        (await BalanceAsync()).Should().Be(348.84m);
        (await Cost()).Should().Be(before);
        (await Pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_INVOICE_POSTED", draft.Id)).Should().Be(1);
        (await Pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_INVOICE_VARIANCE_APPROVED", draft.Id)).Should().Be(0);
        (await ReadInvoiceAsync(draft.Id)).Text.Should().Be(posted.Text);
        (await PostInvoiceAsync(draft.Id)).Code.Should().Be("PROCUREMENT.INVOICE_NOT_DRAFT");
        (await Accountant.PostAsync($"{Invoices}/{draft.Id}/match")).Code.Should().Be("PROCUREMENT.INVOICE_NOT_DRAFT");
    }

    [Theory] // US-05-14-AC1, AC2, TS-05-061, TS-05-062
    [InlineData(102.0000, 349.85)] // the total: 1.01 more
    [InlineData(102.0001, 348.84)] // the price
    public async Task A_larger_difference_needs_the_permission_and_a_reason(double cost, double stated)
    {
        var receipt = await ReceivedAsync();
        var draft = await DraftInvoiceAsync((decimal)stated, Of(receipt, 3, (decimal)cost));
        draft["hasVariance"].GetBoolean().Should().BeTrue();

        var notPermitted = await PostInvoiceAsync(draft.Id, reason: Reason);
        (notPermitted.Status, notPermitted.Code).Should().Be((403, "PROCUREMENT.VARIANCE_APPROVAL_NOT_PERMITTED"));
        var withoutReason = await PostInvoiceAsync(draft.Id, Pharmacy.Owner);
        (withoutReason.Status, withoutReason.Code, withoutReason["match"].GetProperty("hasVariance").GetBoolean()).Should().Be((409, "PROCUREMENT.INVOICE_VARIANCE_APPROVAL_REQUIRED", true));
        (await PostInvoiceAsync(draft.Id, Pharmacy.Owner, "short")).FieldError("varianceReason").Should().Be("PROCUREMENT.REASON_REQUIRED");
        (await ReadInvoiceAsync(draft.Id)).Text.Should().Be(draft.Text);
        ((await LedgerCountAsync(draft.Id)), (await InvoicedAsync(receipt)).Packs).Should().Be((0L, 0));

        var posted = Ok(await PostInvoiceAsync(draft.Id, Pharmacy.Owner, Reason));

        (posted["hasVariance"].GetBoolean(), posted["varianceReason"].GetString(), posted["varianceApprovedBy"].GetGuid()).Should().Be((true, Reason, Pharmacy.OwnerId));
        Lines(posted)[0].GetProperty("isFlagged").GetBoolean().Should().Be(cost > 102);
        (await LedgerAsync(draft.Id)).Should().ContainSingle().Which.Credit.Should().Be(348.84m);
        (await Pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_INVOICE_VARIANCE_APPROVED", draft.Id)).Should().Be(1);
    }

    [Theory] // FR-05-039 and the decision of 2026-12-28
    [InlineData(100, 0, 11.11, "Discount")]
    [InlineData(90, 0, -10, "Price")] // the same net price
    [InlineData(105, 0, 16.67, "Both")]
    public async Task A_line_without_the_discount_of_the_receipt_needs_approval(decimal cost, decimal discount, decimal variance, string difference)
    {
        var receipt = await ReceivedAsync(discount: 10);
        var draft = await DraftInvoiceAsync(cost * 1.14m, Of(receipt, 1, cost, discount)); // the total itself is correct
        static (decimal, bool, string?) Result(ApiResponse of) => (Lines(of)[0].GetProperty("priceVariancePercent").GetDecimal(), Lines(of)[0].GetProperty("isFlagged").GetBoolean(), Lines(of)[0].GetProperty("difference").GetString());

        Result(draft).Should().Be((variance, true, difference));
        var match = Ok(await Accountant.PostAsync($"{Invoices}/{draft.Id}/match"));
        (Result(match), match["hasVariance"].GetBoolean(), match["isTotalFlagged"].GetBoolean()).Should().Be(((variance, true, difference), true, false));
        (await PostInvoiceAsync(draft.Id, reason: Reason)).Code.Should().Be("PROCUREMENT.VARIANCE_APPROVAL_NOT_PERMITTED");
        Result(Ok(await PostInvoiceAsync(draft.Id, Manager, Reason))).Should().Be((variance, true, difference));

        var correct = Ok(await PostInvoiceAsync((await DraftInvoiceAsync(102.60m, Of(receipt, 1, 100, 10))).Id));
        (correct["hasVariance"].GetBoolean(), Lines(correct)[0].GetProperty("difference").ValueKind).Should().Be((false, JsonValueKind.Null));
    }

    [Fact] // FR-05-039: the settings at the time of the posting count
    public async Task The_tolerance_of_the_moment_of_the_posting_counts()
    {
        const string settings = "/api/v1/settings/organization";
        var draft = await DraftInvoiceAsync(120, Of(await ReceivedAsync(), 1, 105)); // 105.00 + 14.70
        await SetAsync(settings, "InvoicePriceTolerancePercent", "5.00");
        try
        {
            var posted = Ok(await PostInvoiceAsync(draft.Id));
            (posted["hasVariance"].GetBoolean(), Lines(posted)[0].GetProperty("isFlagged").GetBoolean()).Should().Be((false, false));
        }
        finally
        {
            await SetAsync(settings, "InvoicePriceTolerancePercent", "2.00");
        }
    }

    [Fact] // US-05-14 edge case (CS-11)
    public async Task The_same_request_posts_once()
    {
        var receipt = await ReceivedAsync();
        var (draft, key) = (await DraftInvoiceAsync(114, Of(receipt, 1)), NewKey());

        (await Accountant.PostAsync($"{Invoices}/{draft.Id}/post")).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REQUIRED");
        var answers = (await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostInvoiceAsync(draft.Id, key: key)))).Append(await PostInvoiceAsync(draft.Id, key: key)).ToList();

        answers.Should().OnlyContain(a => a.Status == 200);
        answers.Select(a => a.Text).Distinct().Should().ContainSingle();
        (await PostInvoiceAsync(draft.Id, key: key, reason: Reason)).Code.Should().Be("COMMON.IDEMPOTENCY_KEY_REUSED");
        ((await LedgerCountAsync(draft.Id)), (await InvoicedAsync(receipt)).Packs).Should().Be((1L, 1));
        Number(Ok(await PostInvoiceAsync((await DraftInvoiceAsync(114, Of(receipt, 1))).Id))).Should().Be(Number(answers[0]) + 1);
    }

    [Fact] // FR-05-038, BR-05-017: two invoices never take the same packs
    public async Task Of_two_invoices_for_the_same_packs_one_is_posted()
    {
        for (var i = 0; i < 6; i++)
        {
            var (first, second) = (await ReceivedAsync(), await ReceivedAsync());
            // The same lines in the opposite order, so that waiting for each other would show.
            var a = await DraftInvoiceAsync(684, Of(first, 3), Of(second, 3));
            var b = await DraftInvoiceAsync(684, Of(second, 3), Of(first, 3));

            var answers = await Task.WhenAll(PostInvoiceAsync(a.Id), PostInvoiceAsync(b.Id, Pharmacy.Owner), PostInvoiceAsync(a.Id, Pharmacy.Owner));

            answers.Count(r => r.Status == 200).Should().Be(1, string.Join('\n', answers.Select(r => r.Text)));
            answers.Where(r => r.Status != 200).Should().OnlyContain(r => r.Code == "PROCUREMENT.INVOICE_NOT_DRAFT" || r.Code == "PROCUREMENT.INVOICE_QUANTITY_EXCEEDS_RECEIVED");
            ((await InvoicedAsync(first)).Packs, (await InvoicedAsync(second)).Packs).Should().Be((3, 3));
            ((await LedgerCountAsync(a.Id)) + (await LedgerCountAsync(b.Id))).Should().Be(1);
        }
    }

    [Fact]
    public async Task Posting_and_editing_at_the_same_moment_never_mix()
    {
        for (var i = 0; i < 6; i++)
        {
            var receipt = await ReceivedAsync();
            var draft = await DraftInvoiceAsync(342, Of(receipt, 3));
            var edit = Accountant.PutAsync($"{Invoices}/{draft.Id}", Invoice(114, Of(receipt, 1)), draft.ETag);
            var post = PostInvoiceAsync(draft.Id, Pharmacy.Owner, ifMatch: i % 2 == 0 ? draft.ETag : null);

            var (edited, posted) = (await edit, await post);

            var packs = (edited.Status, posted.Status) switch { (200, 200) => 1, (409, 200) => 3, (200, 412) => 0, var other => throw new InvalidOperationException($"{other}: {edited.Text} {posted.Text}") };
            (await InvoicedAsync(receipt)).Packs.Should().Be(packs);
            (await Pharmacy.ScalarAsync<decimal>("SELECT COALESCE(sum(credit), 0) FROM procurement.supplier_ledger_entries WHERE source_document_id = @d", ("d", draft.Id))).Should().Be(packs * 114m);
        }
    }

    /// <summary>What a failed posting or cancellation must leave as it was; the shared snapshot has no purchasing tables.</summary>
    private async Task<string> StateAsync(Guid invoice, ApiResponse receipt)
        => $"{(await ReadInvoiceAsync(invoice)).Text} {(await ReadAsync(receipt.Id)).Text} {await LedgerCountAsync(invoice)}";

    [Fact] // US-05-14-AC2, US-05-15-AC2, TS-05-062, TS-05-066 (CS-10)
    public async Task A_failure_at_any_write_leaves_no_trace()
    {
        var receipt = await ReceivedAsync();
        var draft = await DraftInvoiceAsync(400, Of(receipt, 3));
        async Task FailsAsync(string[] tables, Func<Task<ApiResponse>> operation)
        {
            var before = await StateAsync(draft.Id, receipt);
            await Pharmacy.AssertNoTraceAsync(tables, async () =>
            {
                var failed = await operation();
                (await StateAsync(draft.Id, receipt)).Should().Be(before);
                if (failed.Status == 500) throw new InvalidOperationException("rolled back");
            });
        }

        var key = NewKey();
        string[] written = ["platform.idempotency_records", "procurement.goods_receipt_lines", "procurement.supplier_ledger_entries", "platform.audit_logs", "procurement.supplier_invoices"];
        await FailsAsync([.. written, "procurement.supplier_invoice_lines", "org.document_sequences"], () => PostInvoiceAsync(draft.Id, Pharmacy.Owner, Reason, key));
        var posted = Ok(await PostInvoiceAsync(draft.Id, Pharmacy.Owner, Reason, key));
        await FailsAsync(written, () => CancelAsync(draft.Id));
        Ok(await CancelAsync(draft.Id));
        Number(Ok(await PostInvoiceAsync((await DraftInvoiceAsync(342, Of(receipt, 3))).Id))).Should().Be(Number(posted) + 1, "the failed attempts used no number");
    }

    [Fact] // US-05-15-AC1, TS-05-065
    public async Task Cancelling_a_posted_invoice_writes_the_opposite_entry_and_releases_the_packs()
    {
        var receipt = await ReceivedAsync(10);
        var draft = await DraftInvoiceAsync(1140, Of(receipt, 10));
        var number = Ok(await PostInvoiceAsync(draft.Id))["number"].GetString()!;
        (await CancelAsync(draft.Id, reason: "short")).FieldError("reason").Should().Be("PROCUREMENT.REASON_REQUIRED");
        var key = NewKey();

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => CancelAsync(draft.Id, key: key)));

        answers.Select(a => a.Text).Distinct().Should().ContainSingle();
        var cancelled = Ok(answers[0]);
        (cancelled["status"].GetString(), cancelled["number"].GetString(), cancelled["cancelledBy"].GetGuid(), Amount(cancelled, "outstandingAmount"), Amount(cancelled, "totalAmount")).Should().Be(("Cancelled", number, Accountant.Id, 0m, 1140m));
        (await LedgerAsync(draft.Id)).Should().Equal(("Invoice", 0m, 1140m, number), ("InvoiceCancellation", 1140m, 0m, number));
        (await BalanceAsync()).Should().Be(0);
        (await InvoicedAsync(receipt)).Should().Be((0, "NotInvoiced"));
        (await Pharmacy.AuditCountAsync("PROCUREMENT.SUPPLIER_INVOICE_CANCELLED", draft.Id)).Should().Be(1);
        Ok(await PostInvoiceAsync((await DraftInvoiceAsync(1140, Of(receipt, 10))).Id));
    }

    [Fact] // US-05-15-AC1, AC2, TS-05-065, TS-05-066
    public async Task A_draft_leaves_no_entry_and_a_paid_or_cancelled_invoice_is_not_cancelled()
    {
        var receipt = await ReceivedAsync();
        var draft = await DraftInvoiceAsync(114, Of(receipt, 1));
        var cancelled = Ok(await CancelAsync(draft.Id));
        (cancelled["status"].GetString(), cancelled["number"].ValueKind, await LedgerCountAsync(draft.Id)).Should().Be(("Cancelled", JsonValueKind.Null, 0L));
        foreach (var refused in new[] { await CancelAsync(draft.Id), await PostInvoiceAsync(draft.Id) })
        {
            (refused.Status, refused.Code).Should().Be((409, "PROCUREMENT.INVOICE_NOT_DRAFT"));
        }

        foreach (var (status, paid) in new[] { ("PartiallyPaid", 14m), ("Paid", 114m) })
        {
            var invoice = Ok(await PostInvoiceAsync((await DraftInvoiceAsync(114, Of(receipt, 1))).Id)).Id;
            // As a payment does it.
            await Pharmacy.ExecuteAsync("UPDATE procurement.supplier_invoices SET status = @s, paid_amount = @p WHERE id = @id", ("s", status), ("p", paid), ("id", invoice));
            var refused = await CancelAsync(invoice);
            (refused.Status, refused.Code).Should().Be((409, "PROCUREMENT.INVOICE_HAS_ALLOCATIONS"));
            (await LedgerCountAsync(invoice)).Should().Be(1);
        }

        (await InvoicedAsync(receipt)).Packs.Should().Be(2);
    }

    [Fact] // US-05-07-AC3, TS-05-034, FR-05-023: a draft counts too
    public async Task A_receipt_is_reversed_only_after_its_invoices_are_cancelled()
    {
        var receipt = await ReceivedAsync();
        var (draft, posted) = (await DraftInvoiceAsync(114, Of(receipt, 1)), await DraftInvoiceAsync(114, Of(receipt, 1)));
        Ok(await PostInvoiceAsync(posted.Id));

        foreach (var invoice in new[] { posted, draft })
        {
            var refused = await ReverseAsync(receipt.Id);
            (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.RECEIPT_INVOICED"));
            (await ReadAsync(receipt.Id))["status"].GetString().Should().Be("Posted");
            (await Pharmacy.MovementCountAsync(receipt.Id)).Should().Be(1);
            Ok(await CancelAsync(invoice.Id));
        }

        Ok(await ReverseAsync(receipt.Id))["status"].GetString().Should().Be("Reversed");
    }

    [Fact] // FR-05-023: the race between both
    public async Task Of_a_reversal_and_an_invoice_at_the_same_moment_one_wins()
    {
        for (var i = 0; i < 8; i++)
        {
            var (receipt, other) = (await ReceivedAsync(), await ReceivedAsync());
            var existing = i % 2 == 0 ? null : await DraftInvoiceAsync(114, Of(other, 1));
            var invoice = Invoice(228, Of(receipt, 1), Of(other, 1));
            var saving = existing is null ? SaveAsync(invoice) : Accountant.PutAsync($"{Invoices}/{existing.Id}", invoice, existing.ETag);
            var reversal = ReverseAsync(receipt.Id);

            var (saved, reversed) = (await saving, await reversal);

            if (saved.Status is 200 or 201)
            {
                (reversed.Status, reversed.Code).Should().Be((422, "PROCUREMENT.RECEIPT_INVOICED"));
            }
            else
            {
                (saved.Status, saved.Code, reversed.Status).Should().Be((422, "PROCUREMENT.INVOICE_RECEIPT_MISMATCH", 200));
            }
        }
    }
}
