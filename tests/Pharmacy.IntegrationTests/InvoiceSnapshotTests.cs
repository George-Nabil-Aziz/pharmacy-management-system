using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>The data of invoices and returns for a later electronic invoice (US-06-30).</summary>
public sealed class InvoiceSnapshotTests(TestPharmacy pharmacy) : InventoryTest(pharmacy), IAsyncLifetime
{
    public new async Task DisposeAsync()
    {
        await Pharmacy.AssertSalesAsync();
        await base.DisposeAsync();
    }

    private static Task<ApiResponse> OfSaleAsync(TestUser user, Guid sale) => user.GetAsync(user.Pharmacy.Url($"/{sale}/einvoice-snapshot"));

    private static decimal Money(JsonElement element, string property) => element.GetProperty(property).GetDecimal();

    [Fact] // US-06-30-AC1, TS-06-175
    public async Task A_sale_stores_its_invoice_data()
    {
        await Pharmacy.PricesIncludeTaxAsync(false);
        var (drawer, cartId) = (await Pharmacy.DrawerAsync(), Guid.CreateVersion7());
        var (exempt, taxed) = (await Pharmacy.TaxAsync(0), await Pharmacy.TaxAsync(14));
        var (a, b, c) = (await Pharmacy.InStockAsync(60, 10, 85.5m, exempt), await Pharmacy.InStockAsync(20, 20, 120, taxed), await Pharmacy.InStockAsync(50, 10, 12.345m, taxed));
        var patient = await Pharmacy.PatientAsync("Mona Zzsecret");
        var sold = Completed(await drawer.User.PostAsync(Pharmacy.Url(), new // the worked example of SPEC-06 §7.2
        {
            cashSessionId = drawer.Id, cartId, overrideId = await drawer.User.GrantAsync(Pharmacy.Owner, cartId, 10, "Zzsecret is a friend"), approvedDiscountPercent = 10, patientId = patient,
            lines = new[] { Line(a, 2, discount: Percent(10)), Line(b, 7, "BaseUnit"), Line(c, 5) },
            invoiceDiscount = new { type = "Amount", value = 10 }, payments = new[] { Card(100, cardLast4: "4242"), Cash(200) }, expectedTotal = 261.59m,
        }, key: CashDrawer.NewKey()));

        var stored = await OfSaleAsync(drawer.User, sold.Id);

        stored.Status.Should().Be(200, stored.Text);
        (stored["documentType"].GetString(), stored["documentNumber"].GetString(), stored["documentStatus"].GetString(), stored["eInvoiceStatus"].GetString(), stored["schemaVersion"].GetInt32())
            .Should().Be(("Sale", sold["invoiceNumber"].GetString(), "Completed", "NotApplicable", 1));
        var content = stored["content"];
        (content.Text("currency"), content.Text("businessDate"), content.GetProperty("pricesIncludeTax").GetBoolean())
            .Should().Be(("EGP", sold["businessDate"].GetString(), sold["pricesIncludeTax"].GetBoolean()));
        content.GetProperty("issuedAt").GetDateTimeOffset().Should().BeCloseTo(sold["completedAt"].GetDateTimeOffset(), TimeSpan.FromMilliseconds(1), "the database keeps microseconds");
        content.GetProperty("seller").EnumerateObject().Select(p => p.Name).Should().Contain(["nameAr", "taxRegistrationNumber", "commercialRegistrationNumber", "branchNameAr"]);
        foreach (var total in new[] { "grossAmount", "lineDiscountTotal", "invoiceDiscountAmount", "netAmount", "taxAmount", "totalAmount" })
        {
            Money(content, total).Should().Be(sold[total].GetDecimal(), total);
        }

        var lines = content.GetProperty("lines").EnumerateArray().ToList();
        lines.Should().HaveCount(3);
        foreach (var (line, printed) in lines.Zip(sold["lines"].EnumerateArray()))
        {
            foreach (var field in line.EnumerateObject())
            {
                var same = printed.GetProperty(field.Name);
                (field.Value.ValueKind == JsonValueKind.Number ? field.Value.GetDecimal() == same.GetDecimal() : field.Value.GetRawText() == same.GetRawText()).Should().BeTrue($"{field.Name}: {field.Value} and {same}");
            }
        }

        content.GetProperty("taxes").EnumerateArray().Sum(t => Money(t, "taxAmount")).Should().Be(sold["taxAmount"].GetDecimal());
        content.GetProperty("payments").GetRawText().Replace(" ", "", StringComparison.Ordinal).Should().Be("""[{"amount":100,"method":"Card"},{"amount":161.59,"method":"Cash"}]""");
        stored.Text.Should().NotContain("Zzsecret").And.NotContain(patient.ToString()).And.NotContain("4242").And.NotContain("A1B2C3D4", "no buyer, no free text, no card");
    }

    [Fact] // US-06-30-AC1: no prescription and no patient of a dispensing either
    public async Task A_dispensing_sale_tells_nothing_about_the_prescription()
    {
        var pharmacist = await Pharmacy.DrawerAsync(SystemRoles.Pharmacist);
        var medicine = await Pharmacy.InStockAsync(100);
        var rx = await Pharmacy.VerifiedAsync(await Pharmacy.PatientAsync("Mona Zzsecret"), PrescriptionData.Item(medicine, 1));

        var sold = await pharmacist.SoldAsync(10, rx.Dispense(medicine));

        (await OfSaleAsync(pharmacist.User, sold.Id)).Text.Should().NotContain("Zzsecret").And.NotContain(rx["number"].GetString()).And.NotContain(rx.ItemId().ToString());
    }

    [Fact] // US-06-30-AC2, TS-06-176, and the edge case of a void
    public async Task A_snapshot_never_changes()
    {
        var drawer = await Pharmacy.DrawerAsync();
        var sold = await drawer.SoldAsync(10, Line(await Pharmacy.InStockAsync(100)));
        var before = await OfSaleAsync(drawer.User, sold.Id);

        foreach (var sql in new[]
        {
            "UPDATE sales.invoice_snapshots SET content = jsonb_set(content, '{totalAmount}', '1')", "UPDATE sales.invoice_snapshots SET document_number = 'X'", "UPDATE sales.invoice_snapshots SET e_invoice_status = 'Sent'",
            "DELETE FROM sales.invoice_snapshots", "TRUNCATE sales.invoice_snapshots",
        })
        {
            await FluentActions.Awaiting(() => Pharmacy.ExecuteAsync(sql)).Should().ThrowAsync<Npgsql.PostgresException>(sql);
        }

        (await Pharmacy.Owner.SendAsync(HttpMethod.Put, Pharmacy.Url($"/{sold.Id}/einvoice-snapshot"), new { })).Status.Should().Be(405);
        (await Pharmacy.VoidAsync(Pharmacy.Owner, sold.Id)).Status.Should().Be(200);
        var after = await OfSaleAsync(drawer.User, sold.Id);
        (after["documentStatus"].GetString(), after["content"].GetRawText()).Should().Be(("Voided", before["content"].GetRawText()));
    }

    [Fact] // US-06-30-AC3, TS-06-177
    public async Task A_return_refers_to_the_invoice()
    {
        await Pharmacy.PricesIncludeTaxAsync(true);
        var drawer = await Pharmacy.DrawerAsync();
        var medicine = await Pharmacy.InStockAsync(100, packPrice: 11.4m, taxCategoryId: await Pharmacy.TaxAsync(14));
        var sold = await drawer.SoldAsync(22.8m, Line(medicine, 2));
        var original = await OfSaleAsync(drawer.User, sold.Id);

        var done = Completed(await drawer.ReturnAsync(sold.Id, [sold.Back(10)], reason: "Zzsecret changed her mind"));

        var stored = await drawer.User.GetAsync(Pharmacy.ReturnUrl($"/{done.Id}/einvoice-snapshot"));
        stored.Status.Should().Be(200, stored.Text);
        (stored["documentType"].GetString(), stored["documentNumber"].GetString(), stored["eInvoiceStatus"].GetString(), stored["originalSnapshotId"].GetGuid()).Should().Be(("SalesReturn", done["returnNumber"].GetString(), "NotApplicable", original.Id));
        var content = stored["content"];
        (content.GetProperty("original").Text("documentNumber"), content.GetProperty("original").GetProperty("snapshotId").GetGuid()).Should().Be((sold["invoiceNumber"].GetString(), original.Id));
        (Money(content, "totalAmount"), Money(content, "taxAmount"), Money(content, "netAmount")).Should().Be((11.4m, 1.4m, 10m));
        content.GetProperty("lines")[0].GetProperty("quantityBaseUnits").GetInt32().Should().Be(10);
        content.GetProperty("refunds")[0].Text("method").Should().Be("Cash");
        stored.Text.Should().NotContain("Zzsecret");
    }

    [Fact] // US-06-30-AC3: a return that waits has no snapshot before its approval, and a sale of the time before has none at all
    public async Task Documents_without_a_snapshot_are_not_found()
    {
        var (drawer, manager) = (await Pharmacy.DrawerAsync(), await Pharmacy.DrawerAsync(SystemRoles.Manager));
        var medicine = await Pharmacy.InStockAsync(1000, packPrice: 2000);
        var sold = await drawer.SoldAsync(2000, Line(medicine));
        await Pharmacy.ExecuteAsync("""
            ALTER TABLE sales.invoice_snapshots DISABLE TRIGGER invoice_snapshots_immutable;
            DELETE FROM sales.invoice_snapshots;
            ALTER TABLE sales.invoice_snapshots ENABLE TRIGGER invoice_snapshots_immutable;
            """);
        var waiting = await drawer.ReturnAsync(sold.Id, [sold.Back(10)]);
        waiting["status"].GetString().Should().Be("PendingApproval", waiting.Text);
        foreach (var url in new[] { Pharmacy.Url($"/{sold.Id}/einvoice-snapshot"), Pharmacy.ReturnUrl($"/{waiting.Id}/einvoice-snapshot") })
        {
            var missing = await drawer.User.GetAsync(url);
            (missing.Status, missing.Code).Should().Be((404, "COMMON.NOT_FOUND"));
        }

        await manager.SoldAsync(2000, Line(medicine)); // cash for the refund
        (await manager.ApproveAsync(waiting.Id)).Status.Should().Be(200);

        var stored = await drawer.User.GetAsync(Pharmacy.ReturnUrl($"/{waiting.Id}/einvoice-snapshot"));
        (stored.Status, stored.Body.IsNull("originalSnapshotId"), stored["content"].GetProperty("original").Text("documentNumber")).Should().Be((200, true, sold["invoiceNumber"].GetString()));
    }

    [Fact] // US-06-30-AC4, TS-06-178 (another organization: OtherOrganizationTests)
    public async Task Only_who_reads_sales_of_the_branch_reads_it()
    {
        var sold = await (await Pharmacy.DrawerAsync()).SoldAsync(10, Line(await Pharmacy.InStockAsync(100)));

        (await OfSaleAsync(await Pharmacy.UserAsync(SystemRoles.Inventory), sold.Id)).Code.Should().Be("IDENTITY.PERMISSION_DENIED");
        (await (await Pharmacy.UserAsync(SystemRoles.Cashier)).GetAsync(Pharmacy.Url($"/{sold.Id}/einvoice-snapshot").Replace(Pharmacy.BranchId.ToString(), Pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal)))
            .Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await Pharmacy.Owner.GetAsync(Pharmacy.Url($"/{sold.Id}/einvoice-snapshot").Replace(Pharmacy.BranchId.ToString(), Pharmacy.OtherBranchId.ToString(), StringComparison.Ordinal))).Code.Should().Be("COMMON.NOT_FOUND");
    }
}
