using System.Text.Json;
using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>US-05-13: supplier invoices drafted from posted receipt lines. AC4 (another organization) is in OtherOrganizationTests.</summary>
public sealed class SupplierInvoiceDraftTests(TestPharmacy pharmacy) : SupplierInvoiceTest(pharmacy)
{
    [Fact] // US-05-13-AC1, TS-05-057
    public async Task A_draft_has_the_amounts_and_only_a_posted_invoice_counts_as_invoiced()
    {
        var receipt = await ReceivedAsync(discount: 10);

        var draft = await DraftInvoiceAsync(342, Of(receipt, 3));

        (Amount(draft, "subtotalNet"), Amount(draft, "taxAmount"), Amount(draft, "totalAmount"), Amount(draft, "outstandingAmount")).Should().Be((300m, 42m, 342m, 0m));
        (draft["status"].GetString(), draft["number"].ValueKind, draft["hasVariance"].GetBoolean()).Should().Be(("Draft", JsonValueKind.Null, true), "the discount of 10% was left out");
        var line = Lines(draft)[0];
        (line.GetProperty("taxRate").GetDecimal(), line.GetProperty("receiptUnitCostPerPack").GetDecimal(), line.GetProperty("receiptDiscountPercent").GetDecimal(), line.GetProperty("remainingPacks").GetInt32(), line.GetProperty("receiptNumber").GetString())
            .Should().Be((14m, 100m, 10m, 5, receipt["number"].GetString()));
        (await InvoicedAsync(receipt)).Should().Be((0, "NotInvoiced"));
        (await LedgerCountAsync(draft.Id)).Should().Be(0);

        Ok(await PostInvoiceAsync(draft.Id, Manager, Reason));
        (await InvoicedAsync(receipt)).Should().Be((3, "PartiallyInvoiced"));
        Ok(await PostInvoiceAsync((await DraftInvoiceAsync(205.20m, Of(receipt, 2, discount: 10))).Id));
        (await InvoicedAsync(receipt)).Should().Be((5, "FullyInvoiced"));
    }

    [Fact] // US-05-13-AC2, TS-05-058, BR-05-017
    public async Task More_packs_than_remain_are_refused()
    {
        var receipt = await ReceivedAsync();
        Ok(await PostInvoiceAsync((await DraftInvoiceAsync(342, Of(receipt, 3))).Id));

        var refused = await SaveAsync(Invoice(342, Of(receipt, 3)));

        (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.INVOICE_QUANTITY_EXCEEDS_RECEIVED"));
        Codes(refused, "lines[0].invoicedPacks").Should().Equal("PROCUREMENT.INVOICE_QUANTITY_EXCEEDS_RECEIVED");
        refused["remainingPacks"].GetProperty(LineId(receipt).ToString()).GetInt32().Should().Be(2);
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM procurement.supplier_invoices WHERE supplier_id = @s", ("s", Supplier))).Should().Be(1);
        var draft = await DraftInvoiceAsync(228, Of(receipt, 2));
        (await Accountant.PutAsync($"{Invoices}/{draft.Id}", Invoice(342, Of(receipt, 3)), draft.ETag)).Code.Should().Be("PROCUREMENT.INVOICE_QUANTITY_EXCEEDS_RECEIVED");
        (await ReadInvoiceAsync(draft.Id)).Text.Should().Be(draft.Text);
    }

    [Fact] // US-05-13-AC2, TS-05-058, VR-05-023
    public async Task A_supplier_invoice_is_entered_once()
    {
        var receipt = await ReceivedAsync();
        var otherSupplier = await SupplierAsync();
        var others = await ReceivedAsync(supplier: otherSupplier);
        Task<ApiResponse> Save(string number) => SaveAsync(Invoice(114, number, [Of(receipt, 1)]));

        var first = Ok(await Save("Inv-2026/15"), 201);
        foreach (var same in new[] { "INV-2026/15", " inv-2026/15 ", "Inv-٢٠٢٦/١٥" })
        {
            var refused = await Save(same);
            (refused.Status, refused.Code).Should().Be((409, "PROCUREMENT.SUPPLIER_INVOICE_NUMBER_DUPLICATE"), same);
        }

        Ok(await SaveAsync(Invoice(114, "INV-2026/15", [Of(others, 1)], otherSupplier)), 201);
        var second = Ok(await Save("INV-2026/16"), 201);
        (await Accountant.PutAsync($"{Invoices}/{second.Id}", Invoice(114, "INV-2026/15", [Of(receipt, 1)]), second.ETag)).Code.Should().Be("PROCUREMENT.SUPPLIER_INVOICE_NUMBER_DUPLICATE");
        Ok(await CancelAsync(first.Id));
        Ok(await Save("INV-2026/15"), 201);

        var parallel = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Save("INV-PARALLEL")));
        parallel.Select(a => a.Status).Should().BeEquivalentTo([201, 409, 409, 409, 409]);
    }

    [Fact] // VR-05-025, FR-05-036
    public async Task Only_posted_receipts_of_the_supplier_in_the_branch_are_invoiced()
    {
        var (posted, reversed) = (await ReceivedAsync(), await ReceivedAsync());
        Ok(await ReverseAsync(reversed.Id));
        var ofOther = await ReceivedAsync(supplier: await SupplierAsync());
        var draft = await DraftAsync(Line(Taxed, "D1"));

        foreach (var receipt in new[] { reversed, ofOther, draft })
        {
            var refused = await SaveAsync(Invoice(228, Of(posted, 1), Of(receipt, 1)));
            (refused.Status, refused.Code).Should().Be((422, "PROCUREMENT.INVOICE_RECEIPT_MISMATCH"));
            Codes(refused, "lines[1].goodsReceiptLineId").Should().Equal("PROCUREMENT.INVOICE_RECEIPT_MISMATCH");
        }

        var elsewhere = await Pharmacy.Owner.PostAsync($"/api/v1/branches/{Pharmacy.OtherBranchId}/supplier-invoices", Invoice(114, Of(posted, 1)));
        elsewhere.Code.Should().Be("PROCUREMENT.INVOICE_RECEIPT_MISMATCH");
    }

    [Fact] // VR-05-023 … VR-05-026, TS-05-058
    public async Task Wrong_fields_are_reported_together()
    {
        var receipt = await ReceivedAsync();
        var wrong = await SaveAsync(new
        {
            supplierInvoiceNumber = " ", invoiceDate = Date(Today.AddDays(1)), dueDate = Date(Today), supplierStatedTotal = 1.001m, headerDiscountAmount = -1, notes = new string('x', 1001),
            lines = new object?[] { Of(receipt, 0, -1, 101), Of(receipt, 1, 1.00001m, 0.001m), null },
        });

        var expected = new Dictionary<string, string>
        {
            ["supplierId"] = "COMMON.REQUIRED", ["supplierInvoiceNumber"] = "COMMON.REQUIRED", ["invoiceDate"] = "PROCUREMENT.INVOICE_DATE_INVALID", ["dueDate"] = "PROCUREMENT.INVOICE_DATE_INVALID",
            ["supplierStatedTotal"] = "COMMON.OUT_OF_RANGE", ["headerDiscountAmount"] = "PROCUREMENT.INVALID_DISCOUNT", ["notes"] = "COMMON.TOO_LONG",
            ["lines[0].invoicedPacks"] = "PROCUREMENT.INVALID_QUANTITY", ["lines[0].unitCostPerPack"] = "PROCUREMENT.INVALID_UNIT_COST", ["lines[0].discountPercent"] = "PROCUREMENT.INVALID_DISCOUNT",
            ["lines[1].goodsReceiptLineId"] = "COMMON.DUPLICATE", ["lines[1].unitCostPerPack"] = "PROCUREMENT.INVALID_UNIT_COST", ["lines[1].discountPercent"] = "PROCUREMENT.INVALID_DISCOUNT",
            ["lines[2].goodsReceiptLineId"] = "COMMON.REQUIRED",
        };
        expected.ToDictionary(e => e.Key, e => wrong.FieldError(e.Key)).Should().BeEquivalentTo(expected, wrong.Text);

        (await SaveAsync(Invoice(0))).FieldError("lines").Should().Be("COMMON.REQUIRED");
        (await SaveAsync(Invoice(0, [.. Enumerable.Repeat(Of(receipt, 1), 501)]))).FieldError("lines").Should().Be("PROCUREMENT.LINE_LIMIT_EXCEEDED");
        (await SaveAsync(Invoice(0, "D-1", [Of(receipt, 1)], headerDiscount: 100.01m))).FieldError("headerDiscountAmount").Should().Be("PROCUREMENT.INVALID_DISCOUNT");
        (await SaveAsync(Invoice(0, "D-1", [Of(receipt, 1)], Guid.NewGuid()))).Status.Should().Be(404);

        // The tax is not reduced by the discount of the whole invoice.
        var free = Ok(await SaveAsync(Invoice(14, "D-1", [Of(receipt, 1)], headerDiscount: 100)), 201);
        (Amount(free, "totalAmount"), Amount(free, "taxAmount")).Should().Be((14m, 14m));
    }

    [Fact] // FR-05-036: due date from the payment terms
    public async Task The_due_date_comes_from_the_payment_terms()
    {
        var supplier = Ok(await Pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = $"Terms {Guid.NewGuid():N}", paymentTermsDays = 45 }), 201).Id;
        var receipt = await ReceivedAsync(supplier: supplier);
        var date = Today.AddDays(-10);

        var usual = Ok(await SaveAsync(Invoice(114, "T-1", [Of(receipt, 1)], supplier, date: date)), 201);
        var agreed = Ok(await SaveAsync(Invoice(114, "T-2", [Of(receipt, 1)], supplier, date: date, due: date)), 201);

        usual["dueDate"].GetString().Should().Be(Date(date.AddDays(45)));
        agreed["dueDate"].GetString().Should().Be(Date(date));
    }

    [Fact] // FR-05-037, BR-05-023: the rate of the moment of the last save
    public async Task The_tax_rate_is_a_snapshot()
    {
        var medicine = await TaxedAsync(14);
        var receipt = await ReceivedLinesAsync(Supplier, Line(medicine, "TAX", paid: 2, bonus: 0, cost: 100, discount: 0));
        var draft = await DraftInvoiceAsync(114, Of(receipt, 1));
        await Pharmacy.ExecuteAsync("UPDATE catalog.tax_categories SET rate_percent = 10 WHERE id = (SELECT tax_category_id FROM catalog.medicines WHERE id = @m)", ("m", medicine));

        Amount(Ok(await PostInvoiceAsync(draft.Id)), "totalAmount").Should().Be(114m);
        Amount(await DraftInvoiceAsync(110, Of(receipt, 1)), "totalAmount").Should().Be(110m);
    }

    [Fact] // SPEC-05 E-14, FR-05-036
    public async Task A_draft_is_edited_with_the_version_the_user_saw()
    {
        var receipt = await ReceivedAsync();
        var draft = await DraftInvoiceAsync(114, Of(receipt, 1));
        var url = $"{Invoices}/{draft.Id}";

        (await Accountant.PutAsync(url, Invoice(228, Of(receipt, 2)))).Status.Should().Be(428);
        var edited = Ok(await Accountant.PutAsync(url, Invoice(228, Of(receipt, 2)), draft.ETag));
        Amount(edited, "totalAmount").Should().Be(228m);
        (await Accountant.PutAsync(url, Invoice(114, Of(receipt, 1)), draft.ETag)).Status.Should().Be(412);

        await DeactivateSupplierAsync(Supplier);
        edited = Ok(await Accountant.PutAsync(url, Invoice(342, Of(receipt, 3)), edited.ETag));
        (await SaveAsync(Invoice(114, Of(receipt, 1)))).Code.Should().Be("PROCUREMENT.SUPPLIER_INACTIVE");
        (await PostInvoiceAsync(draft.Id)).Code.Should().Be("PROCUREMENT.SUPPLIER_INACTIVE");
        Ok(await CancelAsync(draft.Id));
        (await Accountant.PutAsync(url, Invoice(342, Of(receipt, 3)), edited.ETag)).Code.Should().Be("PROCUREMENT.INVOICE_NOT_DRAFT");
    }

    [Fact] // FR-05-038
    public async Task What_is_not_invoiced_yet_is_listed_from_the_newest_receipt()
    {
        var url = $"/api/v1/branches/{Pharmacy.BranchId}/suppliers/{Supplier}/uninvoiced-receipt-lines";
        var first = await ReceivedAsync(discount: 10);
        var second = await ReceivedLinesAsync(Supplier, Line(Taxed, "U1", paid: 2, bonus: 1), Line(Taxed, "U2", paid: 0, bonus: 4, cost: 0), Line(Taxed, "U3", paid: 1, bonus: 0));
        await ReceivedAsync(supplier: await SupplierAsync());
        await DraftAsync(Line(Taxed, "D2"));
        Ok(await PostInvoiceAsync((await DraftInvoiceAsync(307.80m, Of(first, 3, discount: 10))).Id));

        var open = Ok(await Accountant.GetAsync(url));

        Column(open, l => (l.GetProperty("id").GetGuid(), l.GetProperty("remainingPacks").GetInt32())).Should().Equal((LineId(second), 2), (LineId(second, 2), 1), (LineId(first), 2));
        open["totalCount"].GetInt32().Should().Be(3);
        var line = open["items"][2];
        (line.GetProperty("unitCostPerPack").GetDecimal(), line.GetProperty("discountPercent").GetDecimal(), line.GetProperty("taxRate").GetDecimal(), line.GetProperty("paidPacks").GetInt32()).Should().Be((100m, 10m, 14m, 5));
        Column(Ok(await Accountant.GetAsync($"{url}?receiptId={second.Id}")), l => l.GetProperty("id").GetGuid()).Should().Equal(LineId(second), LineId(second, 2));
        (await Accountant.GetAsync($"/api/v1/branches/{Pharmacy.BranchId}/suppliers/{Guid.NewGuid()}/uninvoiced-receipt-lines")).Status.Should().Be(404);
    }

    [Fact] // FR-05-038: the status of invoicing in the list of receipts
    public async Task Receipts_are_found_by_what_is_invoiced()
    {
        var (none, part, all) = (await ReceivedAsync(), await ReceivedAsync(), await ReceivedAsync());
        var free = await ReceivedLinesAsync(Supplier, Line(Taxed, "F1", paid: 0, bonus: 4, cost: 0));
        var reversed = await ReceivedAsync();
        Ok(await ReverseAsync(reversed.Id));
        await DraftInvoiceAsync(114, Of(none, 1));
        Ok(await PostInvoiceAsync((await DraftInvoiceAsync(684, Of(part, 1), Of(all, 5))).Id));
        async Task<(Guid, string?)[]> Find(string filter) => Column(Ok(await Accountant.GetAsync($"{Receipts}?supplierId={Supplier}{filter}")), r => (r.GetProperty("id").GetGuid(), r.GetProperty("invoicingStatus").GetString()));

        (await Find("")).Should().BeEquivalentTo([(none.Id, "NotInvoiced"), (part.Id, "PartiallyInvoiced"), (all.Id, "FullyInvoiced"), (free.Id, (string?)null), (reversed.Id, null)]);
        foreach (var (receipt, status) in new[] { (none, "NotInvoiced"), (part, "PartiallyInvoiced"), (all, "FullyInvoiced") })
        {
            (await Find($"&invoicingStatus={status}")).Should().Equal((receipt.Id, status));
        }

        (await Accountant.GetAsync($"{Receipts}?invoicingStatus=Some")).FieldError("invoicingStatus").Should().Be("COMMON.INVALID_ENUM");
    }

    [Fact] // SPEC-05 §10.1: list with filters
    public async Task The_list_filters_and_shows_drafts_first()
    {
        var receipt = await ReceivedAsync(10);
        var other = await ReceivedAsync();
        async Task<Guid> Posted(string number, DateOnly date, ApiResponse of) => Ok(await PostInvoiceAsync(Ok(await SaveAsync(Invoice(114, number, [Of(of, 1)], date: date, due: date)), 201).Id)).Id;
        var old = await Posted("LIST-A1", Today.AddDays(-40), receipt);
        var recent = await Posted("LIST-A2", Today, other);
        var draft = Ok(await SaveAsync(Invoice(999, "LIST-B1", [Of(receipt, 1)], date: Today.AddDays(-50))), 201).Id;
        var mine = $"{Invoices}?supplierId={Supplier}";
        async Task<Guid[]> Find(string filter)
        {
            var page = Ok(await Accountant.GetAsync(mine + filter));
            page["totalCount"].GetInt32().Should().Be(page["items"].GetArrayLength());
            return Column(page, i => i.GetProperty("id").GetGuid());
        }

        (await Find("")).Should().Equal(draft, recent, old);
        (await Find("&status=Posted")).Should().Equal(recent, old);
        (await Find("&number=list-a")).Should().Equal(recent, old);
        (await Find($"&number={(await ReadInvoiceAsync(old))["number"].GetString()}")).Should().Equal(old);
        (await Find($"&from={Date(Today.AddDays(-40))}&to={Date(Today.AddDays(-1))}")).Should().Equal(old);
        (await Find($"&goodsReceiptId={receipt.Id}")).Should().Equal(draft, old);
        var items = Ok(await Accountant.GetAsync(mine))["items"];
        items.EnumerateArray().Select(i => (i.GetProperty("isOverdue").GetBoolean(), i.GetProperty("hasVariance").GetBoolean(), i.GetProperty("outstandingAmount").GetDecimal()))
            .Should().Equal((false, true, 0m), (false, false, 114m), (true, false, 114m));

        (await Accountant.GetAsync($"{Invoices}?status=Open")).FieldError("status").Should().Be("COMMON.INVALID_ENUM");
        (await Accountant.GetAsync($"{Invoices}?from=2026-02-01&to=2026-01-01")).FieldError("from").Should().Be("COMMON.OUT_OF_RANGE");
    }

    [Fact] // US-05-13-AC3, US-05-14-AC3, US-05-15-AC3, TS-05-059, TS-05-063, TS-05-067 (CS-07)
    public async Task Only_users_of_the_branch_with_the_permission_see_and_change_invoices()
    {
        var draft = await DraftInvoiceAsync(114, Of(await ReceivedAsync(), 1));
        var one = $"{Invoices}/{draft.Id}";
        foreach (var url in new[] { Invoices, one })
        {
            var denied = await Keeper.GetAsync(url);
            (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
            denied.Text.Should().NotContain(draft["supplierInvoiceNumber"].GetString());
        }

        Ok(await Manager.GetAsync(one));
        foreach (var denied in new[] { await SaveAsync(Invoice(1), Keeper), await Keeper.PutAsync(one, Invoice(1), draft.ETag), await Keeper.PostAsync($"{one}/match"), await PostInvoiceAsync(draft.Id, Keeper), await CancelAsync(draft.Id, Keeper) })
        {
            denied.Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        }

        var elsewhere = $"/api/v1/branches/{Pharmacy.OtherBranchId}/supplier-invoices/{draft.Id}";
        (await Accountant.GetAsync(elsewhere)).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await Pharmacy.Owner.GetAsync(elsewhere)).Status.Should().Be(404);
        (await Pharmacy.Owner.PostAsync($"{elsewhere}/post", key: NewKey())).Status.Should().Be(404);
        (await Pharmacy.Owner.PostAsync($"{elsewhere}/cancel", new { reason = Reason }, key: NewKey())).Status.Should().Be(404);
        (await ReadInvoiceAsync(draft.Id)).Text.Should().Be(draft.Text);
    }
}
