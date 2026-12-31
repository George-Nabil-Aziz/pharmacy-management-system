using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Host.Bootstrap;
using Pharmacy.Modules.Platform.Infrastructure.Audit;
using static Pharmacy.IntegrationTests.SaleData;

namespace Pharmacy.IntegrationTests;

/// <summary>The pharmacy with a record of every kind, and the owner of a second pharmacy in the same database who tries to reach them.</summary>
public sealed class TwoPharmacies : IAsyncLifetime
{
    public TestPharmacy Pharmacy { get; } = new();

    /// <summary>Holds every permission, but in another organization.</summary>
    public TestUser Outsider { get; private set; } = null!;

    public Guid OutsiderBranch { get; private set; }

    public Guid OutsiderMedicine { get; private set; }

    public Guid OutsiderBatch { get; private set; }

    public Db Db => Pharmacy.Factory.Services.GetRequiredService<Db>();

    public async Task InitializeAsync()
    {
        await Pharmacy.InitializeAsync();
        await FillAsync();
        var other = (await new OrganizationProvisioner(Pharmacy.ConnectionString, TimeProvider.System).ProvisionAsync(new ProvisioningDefinition(
            new OrganizationDefinition("Another pharmacy", null),
            new BranchDefinition("GIZ01", "Giza", "Africa/Cairo"),
            new OwnerDefinition("outsider@example.eg", "Other Owner", TestPharmacy.Password)), allowAdditionalOrganization: true)).Value!;
        await Pharmacy.ExecuteAsync("UPDATE identity.users SET must_change_password = false WHERE id = @u", ("u", other.OwnerUserId));
        (Outsider, OutsiderBranch) = (await Pharmacy.SignInAsync(other.OwnerUserId, "outsider@example.eg"), other.BranchId);
        (OutsiderMedicine, OutsiderBatch) = await StockAsync();
    }

    /// <summary>A medicine and a batch of the second pharmacy, for requests that are correct except for the id in the address.</summary>
    private async Task<(Guid Medicine, Guid Batch)> StockAsync()
    {
        async Task<ApiResponse> Post(string url, object? body = null)
        {
            var answer = await Outsider.PostAsync(url, body, key: CashDrawer.NewKey());
            answer.Status.Should().BeInRange(200, 299, $"{url}: {answer.Text}");
            return answer;
        }

        var category = (await Post(CatalogData.Categories, new { nameEn = "Their category" })).Id;
        var form = (await Outsider.GetAsync("/api/v1/catalog/dosage-forms"))["items"][0].GetProperty("id").GetGuid();
        var medicine = (await Post(CatalogData.Medicines, new { tradeNameEn = "Their medicine", packSize = 10, baseUnitNameEn = "tablet", allowSplitPack = true, prescriptionClass = "OTC", price = new { packPrice = 10 }, categoryId = category, dosageFormId = form })).Id;
        var balances = $"/api/v1/branches/{OutsiderBranch}/inventory/opening-balances";
        var draft = (await Post(balances, new { lines = new[] { new { medicineId = medicine, batchNumber = "OB1", expiry = "05/2031", unitCost = 5, units = 100 } } })).Id;
        await Post($"{balances}/{draft}/post");
        return (medicine, await Pharmacy.ScalarAsync<Guid>("SELECT id FROM inventory.batches WHERE organization_id = (SELECT organization_id FROM identity.users WHERE id = @u)", ("u", Outsider.Id)));
    }

    public Task DisposeAsync() => Pharmacy.DisposeAsync();

    private async Task FillAsync()
    {
        var (owner, branch) = (Pharmacy.Owner, $"/api/v1/branches/{Pharmacy.BranchId}");
        async Task<ApiResponse> Post(string url, object? body = null)
        {
            var answer = await owner.PostAsync(url, body, key: CashDrawer.NewKey());
            answer.Status.Should().BeInRange(200, 299, $"{url}: {answer.Text}");
            return answer;
        }

        await Post(CatalogData.Manufacturers, new { nameEn = "Hidden Manufacturer" });
        using var file = new MultipartFormDataContent { { new ByteArrayContent("code,tradeNameEn,category,dosageForm,packSize,baseUnitNameEn,sellingPrice\nHIDDEN-1,Hidden Import,Hidden,TABLET,1,tablet,1"u8.ToArray()), "file", "hidden.csv" } };
        await Post("/api/v1/catalog/imports", file);
        var ingredient = await Pharmacy.IngredientAsync("Hidden Ingredient");
        var medicine = await Pharmacy.InStockAsync(100);
        var medicineUrl = $"{CatalogData.Medicines}/{medicine}";
        (await owner.PutAsync($"{medicineUrl}/ingredients", new[] { new { activeIngredientId = ingredient, strengthValue = 5, strengthUnit = "mg", sortOrder = 1 } }, (await owner.GetAsync(medicineUrl)).ETag)).Status.Should().Be(200);
        await Post($"{medicineUrl}/alternatives", new { alternativeMedicineId = await Pharmacy.InStockAsync(0) });
        await Post($"{medicineUrl}/barcodes", new { code = "4006381333931", format = "Gtin" });
        var batch = await Pharmacy.BatchAsync(medicine, 40);
        await Post($"{branch}/inventory/adjustments", new { lines = new[] { new { batchId = batch, direction = "Decrease", quantity = 1, reasonCode = "TheftOrLoss" } } });
        await Post($"{branch}/inventory/write-offs", new { type = "Damaged", lines = new[] { new { batchId = batch, quantity = 1, note = "Broken during delivery" } } });
        await Post($"{branch}/inventory/opening-balances", new { note = "Hidden", lines = new[] { new { medicineId = medicine, batchNumber = "OB1", expiry = "05/2031", unitCost = 5, units = 10 } } });
        await Post("/api/v1/inventory/reconciliation-runs");
        var stocktake = await Post($"{branch}/inventory/stocktakes", new { type = "Cycle", note = "Hidden", medicineIds = new[] { medicine } });
        (await owner.PostAsync($"{branch}/inventory/stocktakes/{stocktake.Id}/start", ifMatch: stocktake.ETag)).Status.Should().Be(200);

        var supplier = (await Post("/api/v1/suppliers", new { nameEn = "Hidden Supplier" })).Id;
        await Post($"/api/v1/suppliers/{supplier}/contacts", new { name = "Hidden Contact" });
        await Post($"{branch}/supplier-payments", new { supplierId = supplier, paymentDate = PrescriptionData.Today.Iso(), method = "Cash", amount = 5 });
        await Post($"{branch}/goods-receipts", new { supplierId = supplier, supplierDeliveryDate = PrescriptionData.Today.Iso(), lines = Array.Empty<object>() });
        await Post($"{branch}/purchase-orders", new { supplierId = supplier, notes = "Hidden", lines = new[] { new { medicineId = medicine, orderedPacks = 1, expectedUnitCostPerPack = 1 } } });

        await Pharmacy.BatchAsync(medicine, 10, supplier: supplier);
        await Post($"{branch}/supplier-returns", new { supplierId = supplier, reasonCode = "Damaged", lines = new[] { new { medicineId = medicine, quantity = 2 } } });
        var receipt = await Post($"{branch}/goods-receipts", new { supplierId = supplier, supplierDeliveryDate = PrescriptionData.Today.Iso(), lines = new[] { new { medicineId = medicine, batchNumber = "INV1", expiryDate = "05/2031", paidPacks = 2, unitCostPerPack = 5 } } });
        await Post($"{branch}/goods-receipts/{receipt.Id}/post");
        await Post($"{branch}/supplier-invoices", new
        {
            supplierId = supplier, supplierInvoiceNumber = "HIDDEN-1", invoiceDate = PrescriptionData.Today.Iso(), supplierStatedTotal = 5,
            lines = new[] { new { goodsReceiptLineId = receipt["lines"][0].GetProperty("id").GetGuid(), invoicedPacks = 1, unitCostPerPack = 5 } },
        });

        var patient = await Pharmacy.PatientAsync("Hidden Patient");
        await Post($"/api/v1/patients/{patient}/consents", new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" });
        await Post($"/api/v1/patients/{patient}/allergies", new { substanceText = "Latex", severity = "Unknown", source = "PatientReported" });
        await Post($"/api/v1/patients/{patient}/conditions", new { name = "Hidden condition" });
        await Post($"/api/v1/patients/{patient}/notes", new { text = "Hidden note" });
        await Post($"/api/v1/patients/{patient}/exports");
        await Post("/api/v1/prescribers", new { fullName = "Hidden Prescriber" });
        var prescription = await Pharmacy.PrescriptionAsync(new { patientId = patient, items = new[] { PrescriptionData.Item(medicine) } });
        var uploaded = await owner.UploadAsync($"{Pharmacy.Prescriptions()}/{prescription.Id}/attachments", [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[100]]);
        uploaded.Status.Should().Be(201, uploaded.Text);

        var drawer = await CashDrawer.OpenAsync(owner);
        var sale = await drawer.SoldAsync(20, Line(medicine, 2));
        Completed(await drawer.ReturnAsync(sale.Id, [sale.Back(10)]));

        var category = (await Post("/api/v1/expense-categories", new { nameAr = "Hidden", nameEn = "Hidden" })).Id;
        var expense = (await Post($"{branch}/expenses", new { expenseCategoryId = category, amount = 5, expenseDate = PrescriptionData.Today.Iso(), paymentMethod = "Card", paymentSource = "External", description = "Hidden" })).Id;
        (await owner.UploadAsync($"{branch}/expenses/{expense}/attachments", [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[100]])).Status.Should().Be(201);
        await Post("/api/v1/report-exports", new { reportType = "inventory/valuation", branchId = Pharmacy.BranchId, format = "csv" });
        await Pharmacy.UserAsync("CASHIER");
        await Post("/api/v1/audit/chain/verifications");
        await Post("/api/v1/audit/exports", new { format = "csv", filter = new { from = "2026-01-01", to = "2026-12-31" } });
        await Pharmacy.ExecuteAsync("""
            INSERT INTO platform.notifications (id, organization_id, type, parameters, created_at) SELECT @id, @o, 'LOW_STOCK', '{}', now();
            INSERT INTO platform.notification_recipients (organization_id, notification_id, user_id, status, created_at) VALUES (@o, @id, @u, 'Unread', now())
            """, ("id", Guid.CreateVersion7()), ("o", Pharmacy.OrganizationId), ("u", Pharmacy.OwnerId));
    }

    /// <summary>A checksum of every table with the rows of the pharmacy, to prove that nobody else changed them.</summary>
    public async Task<Dictionary<string, string>> ChecksumsAsync()
    {
        await using var s = await Db.OpenAsync();
        var tables = await s.QueryAsync("""
            SELECT table_schema || '.' || table_name FROM information_schema.columns WHERE column_name = 'organization_id' AND table_schema <> 'public'
              AND table_name NOT LIKE 'api_action_logs%' -- written a moment later, also for the requests that filled the pharmacy
            ORDER BY 1
            """, r => r.GetString(0));
        var sums = new Dictionary<string, string>();
        foreach (var table in tables)
        {
            sums[table] = await s.ScalarAsync<string>($"SELECT count(*) || ' ' || COALESCE(md5(string_agg(t::text, '|' ORDER BY t::text)), '') FROM {table} t WHERE organization_id = @o", ("o", Pharmacy.OrganizationId)) ?? "";
        }

        return sums;
    }
}

/// <summary>
/// CS-08 with a real second pharmacy. The first release serves one (D-01), so the generated suite of the security plan is deferred
/// (D-03), but the code already filters every query on the organization, and this proves it for every route that exists.
/// </summary>
public sealed partial class OtherOrganizationTests(TwoPharmacies two) : IClassFixture<TwoPharmacies>
{
    private TestPharmacy Pharmacy => two.Pharmacy;

    [GeneratedRegex(@"\{(\w+)[^}]*\}")]
    private static partial Regex RouteParameter();

    /// <summary>Where the id of a route comes from: the part of the path before the parameter, the parameter, and its table.</summary>
    private static readonly (string Before, string Parameter, string Source)[] Sources =
    [
        ("/barcodes/", "barcodeId", "id FROM catalog.medicine_barcodes"),
        ("/by-barcode/", "code", "code FROM catalog.medicine_barcodes"),
        ("/categories/", "id", "id FROM catalog.medicine_categories"),
        ("/manufacturers/", "id", "id FROM catalog.manufacturers"),
        ("/active-ingredients/", "id", "id FROM catalog.active_ingredients"),
        ("/dosage-forms/", "id", "id FROM catalog.dosage_forms"),
        ("/tax-categories/", "id", "id FROM catalog.tax_categories"),
        ("/medicines/", "id", "id FROM catalog.medicines"),
        ("/", "medicineId", "id FROM catalog.medicines"),
        ("/", "alternativeId", "alternative_medicine_id FROM catalog.medicine_alternatives"),
        ("/batches/", "id", "id FROM inventory.batches"),
        ("/adjustments/", "id", "id FROM inventory.stock_documents WHERE type = 'StockAdjustment'"),
        ("/write-offs/", "id", "id FROM inventory.stock_documents WHERE type = 'WriteOff'"),
        ("/opening-balances/", "id", "id FROM inventory.stock_documents WHERE type = 'OpeningBalance'"),
        ("/stocktakes/", "id", "id FROM inventory.stocktakes"),
        ("/stocktakes/{id:guid}/lines/", "lineId", "id FROM inventory.stocktake_lines"),
        ("/reconciliation-runs/", "runId", "id FROM inventory.reconciliation_runs"),
        ("/goods-receipts/", "id", "id FROM procurement.goods_receipts"),
        ("/purchase-orders/", "id", "id FROM procurement.purchase_orders"),
        ("/supplier-returns/", "id", "id FROM procurement.supplier_returns"),
        ("/supplier-invoices/", "id", "id FROM procurement.supplier_invoices"),
        ("/", "supplierId", "id FROM procurement.suppliers"),
        ("/supplier-payments/", "paymentId", "id FROM procurement.supplier_payments"),
        ("/", "contactId", "id FROM procurement.supplier_contacts"),
        ("/", "patientId", "id FROM patients.patients"),
        ("/", "allergyId", "id FROM patients.patient_allergies"),
        ("/", "conditionId", "id FROM patients.patient_conditions"),
        ("/", "noteId", "id FROM patients.patient_notes"),
        ("/", "prescriberId", "id FROM prescriptions.prescribers"),
        ("/", "prescriptionId", "id FROM prescriptions.prescriptions"),
        ("/", "itemId", "id FROM prescriptions.prescription_items"),
        ("/", "attachmentId", "id FROM prescriptions.prescription_attachments"),
        ("/cash-sessions/", "sessionId", "id FROM sales.cash_sessions"),
        ("/sessions/", "sessionId", "id FROM identity.sessions WHERE user_id IN (SELECT u.id FROM identity.users u WHERE u.email LIKE 'cashier%')"),
        ("/", "saleId", "id FROM sales.sales"),
        ("/", "returnId", "id FROM sales.sales_returns"),
        ("/", "lineId", "id FROM sales.sales_return_lines"),
        ("/", "userId", "id FROM identity.users WHERE email LIKE 'cashier%'"),
        ("/", "roleId", "id FROM identity.roles WHERE system_code = 'CASHIER'"),
        ("/", "categoryId", "id FROM finance.expense_categories"),
        ("/", "expenseId", "id FROM finance.expenses"),
        ("/", "expenseAttachmentId", "id FROM finance.expense_attachments"),
        ("/imports/", "jobId", "id FROM catalog.import_jobs"),
        ("/exports/", "id", "id FROM platform.file_exports"),
        ("/logs/", "id", "id FROM platform.audit_logs"),
        ("/exports/", "id", "id FROM platform.file_exports"),
        ("/chain/verifications/", "id", "id FROM platform.audit_chain_verifications"),
        ("/notifications/", "id", "id FROM platform.notifications"),
        ("/notification-rules/", "type", "'LOW_STOCK'"),
        ("/settings/", "key", "'NearExpiryThresholdDays'"), // the same key for everyone; the branch of the route is what counts
    ];

    /// <summary>Correct bodies for routes whose request differs from what the record shows, by the end of the path.</summary>
    private object? Body(string path) => path switch
    {
        _ when path.EndsWith("/ingredients", StringComparison.Ordinal) => Array.Empty<object>(),
        _ when path.EndsWith("/classification", StringComparison.Ordinal) => new { prescriptionClass = "OTC", reason = Reason },
        _ when path.EndsWith("/barcodes", StringComparison.Ordinal) => new { code = "PH-7788", format = "Internal" },
        _ when path.Contains("/reorder-settings/", StringComparison.Ordinal) => new { minQuantity = 5, maxQuantity = 40 },
        _ when path.EndsWith("/opening-balances/{id:guid}", StringComparison.Ordinal) => new { lines = new[] { new { medicineId = two.OutsiderMedicine, batchNumber = "OB2", expiry = "05/2031", unitCost = 5, units = 10 } } },
        _ when path.EndsWith("/adjustments/{id:guid}", StringComparison.Ordinal) => new { lines = new[] { new { batchId = two.OutsiderBatch, direction = "Decrease", quantity = 1, reasonCode = "TheftOrLoss" } } },
        _ when path.EndsWith("/write-offs/{id:guid}", StringComparison.Ordinal) => new { type = "Damaged", lines = new[] { new { batchId = two.OutsiderBatch, quantity = 1, note = "Broken during delivery" } } },
        _ when path.EndsWith("/stocktakes/{id:guid}/lines", StringComparison.Ordinal) => new { medicineId = two.OutsiderMedicine, batchNumber = "ST1", expiry = "05/2031", countedQuantity = 1 },
        _ when path.EndsWith("/stocktakes/{id:guid}/lines/{lineId:guid}", StringComparison.Ordinal) => new { countedQuantity = 1 },
        _ when path.EndsWith("/unit-cost", StringComparison.Ordinal) => new { unitCost = 1 },
        _ when path.EndsWith("/return-for-recount", StringComparison.Ordinal) => new { lineIds = new[] { Guid.NewGuid() }, reason = Reason },
        _ when path.EndsWith("/allergy-checks", StringComparison.Ordinal) => new { medicineIds = new[] { two.OutsiderMedicine } },
        _ when path.EndsWith("/substitutions", StringComparison.Ordinal) => new { substituteMedicineId = two.OutsiderMedicine, substituteQuantityBaseUnits = 1, reason = "OutOfStock", patientConsentObtained = true },
        _ when path.EndsWith("/alert-overrides", StringComparison.Ordinal) => new { alertType = "Allergy", alertKey = "none", itemId = Guid.NewGuid(), reason = Reason },
        _ when path.EndsWith("/alternatives", StringComparison.Ordinal) => new { alternativeMedicineId = two.OutsiderMedicine },
        _ when path.EndsWith("/anonymize", StringComparison.Ordinal) => new { confirmationCode = "PAT-000001", reason = Reason },
        _ when path.EndsWith("/merge", StringComparison.Ordinal) => new { sourcePatientId = Guid.NewGuid(), reason = Reason },
        _ when path.EndsWith("/roles", StringComparison.Ordinal) => new { roleIds = new[] { Guid.NewGuid() } },
        _ when path.EndsWith("/clone", StringComparison.Ordinal) => new { nameEn = "A copy", nameAr = "نسخة" },
        _ when path.EndsWith("/scope", StringComparison.Ordinal) => new { allBranches = true },
        _ when path.EndsWith("/password-reset", StringComparison.Ordinal) => new { mode = "temporaryPassword" },
        _ when path.Contains("/contacts", StringComparison.Ordinal) => new { name = "Somebody" },
        _ when path.EndsWith("/goods-receipts/{id:guid}", StringComparison.Ordinal) => new { supplierId = Guid.NewGuid(), supplierDeliveryDate = PrescriptionData.Today.Iso(), lines = Array.Empty<object>() },
        _ when path.EndsWith("/purchase-orders/{id:guid}", StringComparison.Ordinal) => new { supplierId = Guid.NewGuid(), lines = Array.Empty<object>() },
        _ when path.EndsWith("/supplier-returns/{id:guid}", StringComparison.Ordinal) => new { supplierId = Guid.NewGuid(), reasonCode = "Damaged", lines = new[] { new { medicineId = two.OutsiderMedicine, quantity = 1 } } },
        _ when path.EndsWith("/supplier-invoices/{id:guid}", StringComparison.Ordinal) => new
        {
            supplierId = Guid.NewGuid(), supplierInvoiceNumber = "X-1", invoiceDate = PrescriptionData.Today.Iso(), supplierStatedTotal = 5, lines = new[] { new { goodsReceiptLineId = Guid.NewGuid(), invoicedPacks = 1, unitCostPerPack = 5 } },
        },
        _ when path.EndsWith("/expense-categories/{categoryId:guid}", StringComparison.Ordinal) => new { nameAr = "Theirs", nameEn = "Theirs" },
        _ when path.EndsWith("/allocations", StringComparison.Ordinal) => new { allocations = new[] { new { supplierInvoiceId = Guid.NewGuid(), amount = 1 } } },
        _ when path.EndsWith("/opening-balance", StringComparison.Ordinal) => new { amount = 5, asOfDate = PrescriptionData.Today.Iso() },
        _ when path.EndsWith("/items", StringComparison.Ordinal) => new { freeTextMedicineName = "Something", prescribedQuantity = 1, prescribedUnit = "Pack" },
        _ when path.EndsWith("/consents", StringComparison.Ordinal) => new { purpose = "MedicalDataStorage", status = "Granted", method = "Verbal" },
        _ when path.EndsWith("/allergies", StringComparison.Ordinal) || path.EndsWith("/{allergyId:guid}", StringComparison.Ordinal) => new { substanceText = "Pollen", severity = "Unknown", source = "PatientReported" },
        _ when path.EndsWith("/allergy-status", StringComparison.Ordinal) => new { allergyStatus = "NoKnownAllergies" },
        _ when path.EndsWith("/conditions/{conditionId:guid}/status", StringComparison.Ordinal) => new { status = "Resolved", reason = Reason },
        _ when path.EndsWith("/conditions", StringComparison.Ordinal) || path.EndsWith("/{conditionId:guid}", StringComparison.Ordinal) => new { name = "Something" },
        _ when path.EndsWith("/notes", StringComparison.Ordinal) => new { text = "Something" },
        _ when path.EndsWith("/status", StringComparison.Ordinal) => new { status = "Inactive", reason = Reason },
        _ when path.EndsWith("/movements", StringComparison.Ordinal) => new { type = "CashIn", amount = 5, reasonCategory = "Other", note = "Change coins added" },
        _ when path.EndsWith("close", StringComparison.Ordinal) => new { countedCash = 0, reason = Reason, varianceNote = Reason },
        _ when path.EndsWith("/return-quote", StringComparison.Ordinal) => new { lines = new[] { new { saleLineId = Guid.NewGuid(), quantityBaseUnits = 1 } } },
        _ when path.EndsWith("/disposition", StringComparison.Ordinal) => new { disposition = "Restocked" },
        _ => null,
    };

    private const string Reason = "A reason that is long enough";

    private List<RouteEndpoint> Endpoints()
        => [.. Pharmacy.Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<AccessPolicy>() is not null && e.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .Where(e => !Path(e).StartsWith("/test/", StringComparison.Ordinal))];

    private static string Path(RouteEndpoint e) => "/" + e.RoutePattern.RawText!.Trim('/');

    private static HttpMethod Method(RouteEndpoint e) => new(e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods[0] ?? "GET");

    /// <summary>The address with ids of the first pharmacy, and the same with ids that nobody has.</summary>
    private async Task<(string Theirs, string Nobodys)> AddressesAsync(string path, Guid branch)
    {
        var values = new Dictionary<string, string>();
        foreach (Match match in RouteParameter().Matches(path))
        {
            var name = match.Groups[1].Value;
            if (name == "branchId")
            {
                continue;
            }

            var before = path[..match.Index];
            var source = Sources.FirstOrDefault(s => s.Parameter == name && before.EndsWith(s.Before, StringComparison.Ordinal));
            source.Source.Should().NotBeNull($"a new route parameter needs a line in Sources: {path}");
            values[name] = source.Source.StartsWith('\'') ? source.Source.Trim('\'')
                : (await Pharmacy.ScalarAsync<object>($"SELECT {(source.Source.Split(" WHERE ", 2) is [var from, var condition] ? $"{from} WHERE organization_id = @o AND {condition}" : source.Source + " WHERE organization_id = @o")} LIMIT 1", ("o", Pharmacy.OrganizationId))).ToString()!;
        }

        string Fill(Func<string, string> value) => RouteParameter().Replace(path, m => m.Groups[1].Value == "branchId" ? branch.ToString() : value(m.Groups[1].Value));
        return (Fill(name => values[name]), Fill(name => name switch { "key" or "type" => values[name], "code" => "4006381333948", _ => Guid.NewGuid().ToString() }));
    }

    /* US-08-19-AC4, US-06-30-AC4 (TS-08-110, TS-06-178), US-02-01-AC3, US-02-06-AC8, US-03-01-AC7, US-03-07-AC4, US-10-04-AC6, US-10-09-AC4, US-10-10-AC4, US-10-13-AC4 (TS-02-003, TS-02-036, TS-03-007, TS-03-053, TS-10-025,
       TS-10-057, TS-10-061, TS-10-073); the part about another organization of US-04-07-AC5, US-04-11-AC8, US-04-12-AC6, US-04-13-AC7,
       US-06-16-AC5, US-06-17-AC4, US-06-18-AC5 (their other parts are in AuthorizationTests), US-05-09-AC4, US-05-10-AC4, US-05-11-AC4, US-05-12-AC4 (TS-05-044, TS-05-048, TS-05-052, TS-05-056), US-05-16-AC4, US-05-17-AC4 (TS-05-072, TS-05-076), US-05-13-AC4, US-05-14-AC4, US-05-15-AC4 (TS-05-060, TS-05-064, TS-05-068), and US-08-06-AC5; US-03-14-AC4, US-03-15-AC4 (TS-03-081, TS-03-085);
       US-04-17-AC7, US-04-23-AC6, US-04-24-AC7, US-04-25-AC8 (TS-04-123, TS-04-165, TS-04-172, TS-04-180),
       US-05-18-AC4, US-05-19-AC4, US-05-20-AC4, US-05-21-AC4, US-09-13-AC4 (TS-05-080, TS-05-084, TS-05-088, TS-05-092, TS-09-078); US-09-14-AC4, US-09-15-AC4, US-09-16-AC4 (TS-09-082, TS-09-086, TS-09-090); US-09-19-AC4 (TS-09-102), whose file of the other pharmacy is unknown like any other id;
       US-07-08-AC7, US-07-09-AC6, US-07-10-AC6, US-07-11-AC4, US-07-13-AC7, US-03-13-AC4, US-07-17-AC8, US-07-16-AC7, US-03-16-AC4 (TS-07-063, TS-07-068, TS-07-074, TS-07-078, TS-07-090, TS-07-115, TS-07-108, TS-03-089);
       US-03-17-AC4, US-05-23-AC4, US-05-24-AC4 (TS-03-093, TS-05-100, TS-05-104) */
    [Fact]
    public async Task Ids_of_another_pharmacy_answer_like_ids_that_nobody_has()
    {
        var before = await two.ChecksumsAsync();
        var wrong = new List<string>();
        foreach (var endpoint in Endpoints().Where(e => RouteParameter().Matches(Path(e)).Any(m => m.Groups[1].Value is not ("branchId" or "key" or "type")))
            .Where(e => !Path(e).StartsWith("/api/v1/platform/jobs/", StringComparison.Ordinal))) // runs of the server, which belong to no pharmacy
        {
            var (method, name) = (Method(endpoint), $"{Method(endpoint)} {Path(endpoint)}");
            var (theirs, nobodys) = await AddressesAsync(Path(endpoint), two.OutsiderBranch);
            // A correct request where one can be made from what the owner of the record sees, so that not the validation refuses it.
            var own = method == HttpMethod.Get ? null : await Pharmacy.Owner.GetAsync(theirs.Replace(two.OutsiderBranch.ToString(), Pharmacy.BranchId.ToString(), StringComparison.Ordinal));
            object? body = method == HttpMethod.Get ? null : Body(Path(endpoint)) ?? (own!.Status == 200 && own.Body.ValueKind == JsonValueKind.Object ? own.Body : new { reason = Reason });

            Task<ApiResponse> Send(string url) => url.EndsWith("/attachments", StringComparison.Ordinal) && method == HttpMethod.Post // takes a file, not JSON
                ? two.Outsider.UploadAsync(url, [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[100]])
                : two.Outsider.SendAsync(method, url, body, own?.ETag ?? "\"1\"", CashDrawer.NewKey());
            var (answer, expected) = (await Send(theirs), await Send(nobodys));

            // 405: patients and suppliers are never deleted, whoever asks.
            if (answer.Status is not (404 or 405) || (answer.Status, answer.Code) != (expected.Status, expected.Code))
            {
                wrong.Add($"{name}: {answer.Status} {answer.Code}, unknown id {expected.Status} {expected.Code} {(answer.Body.ValueKind == JsonValueKind.Object && answer.Body.TryGetProperty("errors", out var errors) ? errors.GetRawText() : "")}");
            }
        }

        string.Join("\n", wrong).Should().BeEmpty();
        var after = await two.ChecksumsAsync();
        after.Where(t => before[t.Key] != t.Value).Select(t => t.Key).Should().BeSubsetOf(["platform.audit_logs", "patients.patient_access_logs"], "only the reads of the owner above are logged");
        (await Pharmacy.ScalarAsync<long>("""
            SELECT (SELECT count(*) FROM platform.audit_logs WHERE organization_id = @o AND actor_user_id = @u) + (SELECT count(*) FROM patients.patient_access_logs WHERE organization_id = @o AND user_id = @u)
            """, ("o", Pharmacy.OrganizationId), ("u", two.Outsider.Id))).Should().Be(0);
    }

    [Fact] // US-02-10-AC2, US-03-08-AC4, US-10-11-AC4, US-10-17-AC4, US-10-19-AC4, US-09-01-AC7, US-09-10-AC4, US-09-18-AC4, US-09-02-AC7, US-09-04-AC7, US-09-06-AC5, US-09-09-AC4, US-09-11-AC4, US-09-12-AC4, US-09-17-AC4, US-09-20-AC4, US-09-21-AC4, US-09-22-AC4, US-10-15-AC4 (TS-09-114, TS-10-081; TS-09-016, TS-09-030, TS-09-043, TS-09-062, TS-09-070, TS-09-074, TS-09-094, TS-09-106, TS-09-110), TS-02-054, TS-03-057, TS-10-089, TS-10-097
    public async Task A_branch_of_another_pharmacy_does_not_exist()
    {
        var wrong = new List<string>();
        await Parallel.ForEachAsync(Endpoints().Where(e => Path(e).Contains("{branchId}", StringComparison.Ordinal)), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (endpoint, _) =>
        {
            var (theirs, _) = await AddressesAsync(Path(endpoint), Pharmacy.BranchId);
            var answer = theirs.EndsWith("/attachments", StringComparison.Ordinal) && Method(endpoint) == HttpMethod.Post // takes a file, not JSON
                ? await two.Outsider.UploadAsync(theirs, [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[100]])
                : await two.Outsider.SendAsync(Method(endpoint), theirs, Method(endpoint) == HttpMethod.Get ? null : new { });
            if ((answer.Status, answer.Code) != (404, "ORG.BRANCH_NOT_FOUND"))
            {
                lock (wrong)
                {
                    wrong.Add($"{Method(endpoint)} {Path(endpoint)}: {answer.Status} {answer.Code}");
                }
            }
        });
        string.Join("\n", wrong).Should().BeEmpty();
    }

    [Fact] // US-06-25-AC5, and the part about another organization of US-06-12-AC8
    public async Task A_sale_cannot_name_a_medicine_or_patient_of_another_pharmacy()
    {
        var patient = await Pharmacy.ScalarAsync<Guid>("SELECT id FROM patients.patients WHERE organization_id = @o LIMIT 1", ("o", Pharmacy.OrganizationId));
        var medicine = await Pharmacy.ScalarAsync<Guid>("SELECT id FROM catalog.medicines WHERE organization_id = @o LIMIT 1", ("o", Pharmacy.OrganizationId));
        var opened = await two.Outsider.PostAsync($"/api/v1/branches/{two.OutsiderBranch}/cash-sessions", new { openingFloat = 0 }, key: CashDrawer.NewKey());
        opened.Status.Should().Be(201, opened.Text);
        Task<ApiResponse> Sell(Guid sold, Guid? to) => two.Outsider.PostAsync($"/api/v1/branches/{two.OutsiderBranch}/sales",
            new { cashSessionId = opened.Id, patientId = to, lines = new[] { Line(sold) }, payments = new[] { Cash(10) }, expectedTotal = 10 }, key: CashDrawer.NewKey());

        var (byMedicine, byPatient) = (await Sell(medicine, null), await Sell(two.OutsiderMedicine, patient));

        (byMedicine.Status, byMedicine.Code).Should().Be((422, "SALES.MEDICINE_NOT_SELLABLE"), byMedicine.Text);
        var unknown = await Sell(two.OutsiderMedicine, Guid.NewGuid());
        (byPatient.Status, byPatient.Code).Should().Be((404, "PATIENTS.NOT_FOUND"), byPatient.Text).And.Be((unknown.Status, unknown.Code));
        byPatient.Text.Should().NotContain("Hidden");
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM sales.sales WHERE cash_session_id = @c", ("c", opened.Id))).Should().Be(0);
        Completed(await Sell(two.OutsiderMedicine, null)); // the same sale without the foreign ids
    }

    [Fact] // US-03-18-AC4, US-05-22-AC4 (TS-03-097, TS-05-096): ids in the request and not in the address
    public async Task Labels_and_suggested_orders_cannot_name_records_of_another_pharmacy()
    {
        var medicine = await Pharmacy.ScalarAsync<Guid>("SELECT id FROM catalog.medicines WHERE organization_id = @o AND status = 'Active' LIMIT 1", ("o", Pharmacy.OrganizationId));
        var name = await Pharmacy.ScalarAsync<string>("SELECT trade_name_en FROM catalog.medicines WHERE id = @m", ("m", medicine));
        var supplier = await Pharmacy.ScalarAsync<Guid>("SELECT id FROM procurement.suppliers WHERE organization_id = @o LIMIT 1", ("o", Pharmacy.OrganizationId));
        var branch = $"/api/v1/branches/{two.OutsiderBranch}";
        Task<ApiResponse> Label(Guid id) => two.Outsider.PostAsync($"{branch}/catalog/shelf-labels", new { template = "50x30", items = new[] { new { medicineId = two.OutsiderMedicine, copies = 1 }, new { medicineId = id, copies = 1 } } });
        Task<ApiResponse> Order(Guid id, Guid from) => two.Outsider.PostAsync($"{branch}/purchase-suggestions/create-orders",
            new { lines = new[] { new { medicineId = id, supplierId = from, orderedPacks = 1, expectedUnitCostPerPack = 1 } } }, key: CashDrawer.NewKey());

        var label = await Label(medicine);
        (label.Status, label.Code).Should().Be((404, "CATALOG.MEDICINE_NOT_FOUND"));
        label.Text.Should().NotContain(name);

        var own = await two.Outsider.PostAsync("/api/v1/suppliers", new { nameEn = "Their supplier" });
        (await two.Outsider.PutAsync($"{branch}/inventory/reorder-settings/{two.OutsiderMedicine}", new { minQuantity = 5000, maxQuantity = 6000 })).Status.Should().Be(200);
        foreach (var answer in new[] { await Order(medicine, own.Id), await Order(two.OutsiderMedicine, supplier) })
        {
            (answer.Status, answer.Code).Should().Be((404, "COMMON.NOT_FOUND"), answer.Text);
            answer.Text.Should().NotContain("Hidden").And.NotContain(name);
        }

        (await Label(two.OutsiderMedicine)).Status.Should().Be(400, "it is twice in the request");
        (await Order(two.OutsiderMedicine, own.Id)).Status.Should().Be(201, "the same order without the foreign ids");
        (await two.Outsider.GetAsync($"{branch}/purchase-suggestions")).Text.Should().NotContain("Hidden");
    }

    [Fact] // US-10-07-AC5, TS-10-043: each pharmacy finds, tells and reads only its own
    public async Task Suspicious_activity_belongs_to_its_own_pharmacy()
    {
        var cashier = await Pharmacy.UserAsync("CASHIER");
        for (var i = 0; i < 4; i++)
        {
            await Pharmacy.ExecuteAsync("""
                INSERT INTO platform.audit_logs (id, organization_id, branch_id, actor_user_id, action, entity_type, entity_id, correlation_id, occurred_at) VALUES (gen_random_uuid(), @o, @b, @u, 'SALES.SALE_VOIDED', 'Sale', gen_random_uuid(), 'c', '2025-03-05T10:00:00Z')
                """, ("o", Pharmacy.OrganizationId), ("b", Pharmacy.BranchId), ("u", cashier.Id));
        }

        var evaluator = Pharmacy.Factory.Services.GetRequiredService<SuspiciousActivityEvaluator>();
        await evaluator.EvaluateAsync(Pharmacy.OrganizationId, new DateOnly(2025, 3, 5), CancellationToken.None);
        await evaluator.EvaluateAsync(await Pharmacy.ScalarAsync<Guid>("SELECT organization_id FROM identity.users WHERE id = @u", ("u", two.Outsider.Id)), new DateOnly(2025, 3, 5), CancellationToken.None);

        const string url = "/api/v1/audit/reports/suspicious-activity?date=2025-03-05";
        (await Pharmacy.Owner.GetAsync(url))["items"].GetArrayLength().Should().Be(1);
        (await two.Outsider.GetAsync(url))["items"].GetArrayLength().Should().Be(0);
        (await Pharmacy.ScalarAsync<long>("SELECT count(*) FROM platform.notification_recipients r JOIN platform.notifications n ON n.id = r.notification_id WHERE n.type = 'SUSPICIOUS_ACTIVITY_DETECTED' AND r.user_id = @u", ("u", two.Outsider.Id))).Should().Be(0);
    }

    [Fact] // CS-08 for lists: nothing of the other pharmacy appears, not even an id
    public async Task No_list_contains_anything_of_another_pharmacy()
    {
        await using var s = await two.Db.OpenAsync();
        var tables = await s.QueryAsync("""
            SELECT table_schema || '.' || table_name FROM information_schema.columns c WHERE column_name = 'organization_id' AND table_schema <> 'public'
                AND EXISTS (SELECT 1 FROM information_schema.columns i WHERE (i.table_schema, i.table_name, i.column_name, i.data_type) = (c.table_schema, c.table_name, 'id', 'uuid'))
            """, r => r.GetString(0));
        var ids = new HashSet<string>();
        foreach (var table in tables)
        {
            ids.UnionWith(await s.QueryAsync($"SELECT id::text FROM {table} WHERE organization_id = @o", r => r.GetString(0), ("o", Pharmacy.OrganizationId)));
        }

        ids.Should().HaveCountGreaterThan(50);
        var (lists, wrong) = (0, new List<string>());
        foreach (var path in Endpoints().Where(e => Method(e) == HttpMethod.Get).Select(Path).Where(p => !RouteParameter().Matches(p).Any(m => m.Groups[1].Value != "branchId")))
        {
            var answer = await two.Outsider.GetAsync(path.Replace("{branchId}", two.OutsiderBranch.ToString(), StringComparison.Ordinal) + "?q=Hidden");
            lists += answer.Status == 200 ? 1 : 0;
            if (ids.FirstOrDefault(answer.Text.Contains) is { } id)
            {
                wrong.Add($"{path}: {id}");
            }

            if (answer.Text.Contains("Hidden", StringComparison.Ordinal))
            {
                wrong.Add($"{path}: a name");
            }
        }

        lists.Should().BeGreaterThan(25);
        string.Join("\n", wrong).Should().BeEmpty();
    }

    [Theory] // The code of each refusal is the one of a record that does not exist (stories of the test above)
    [InlineData("GET", "/api/v1/branches/{branch}", "ORG.BRANCH_NOT_FOUND")]
    [InlineData("PUT", "/api/v1/branches/{branch}", "ORG.BRANCH_NOT_FOUND")]
    [InlineData("PUT", "/api/v1/catalog/manufacturers/{manufacturer}", "CATALOG.REFERENCE_DATA_NOT_FOUND")]
    [InlineData("GET", "/api/v1/catalog/medicines/{medicine}/price-history", "CATALOG.MEDICINE_NOT_FOUND")]
    [InlineData("PUT", "/api/v1/catalog/medicines/{medicine}/price", "CATALOG.MEDICINE_NOT_FOUND")]
    [InlineData("GET", "/api/v1/audit/logs/{audit}", "COMMON.NOT_FOUND")]
    [InlineData("POST", "/api/v1/notifications/{notification}/read", "NOTIFICATIONS.NOT_FOUND")]
    public async Task The_refusal_has_the_code_of_a_missing_record(string method, string path, string code)
    {
        var url = path;
        foreach (var (name, table) in new[] { ("branch", "org.branches"), ("manufacturer", "catalog.manufacturers"), ("medicine", "catalog.medicines"), ("audit", "platform.audit_logs"), ("notification", "platform.notifications") })
        {
            url = url.Replace($"{{{name}}}", (await Pharmacy.ScalarAsync<Guid>($"SELECT id FROM {table} WHERE organization_id = @o LIMIT 1", ("o", Pharmacy.OrganizationId))).ToString(), StringComparison.Ordinal);
        }

        object? body = method == "GET" ? null : new { nameEn = "Taken over", nameAr = "Taken over", code = "TAKEN", name = "Taken over", timeZone = "Africa/Cairo", packPrice = 1, reason = Reason };
        var answer = await two.Outsider.SendAsync(new HttpMethod(method), url, body, "\"1\"");

        (answer.Status, answer.Code).Should().Be((404, code));
    }

    [Fact] // US-02-01-AC4, US-01-14-AC4, TS-02-004, TS-01-071 (US-02-09 and US-01-14 name the codes)
    public async Task Roles_and_branches_of_another_pharmacy_cannot_be_assigned()
    {
        var user = await two.Outsider.PostAsync("/api/v1/users", new
        {
            email = $"colleague{Guid.NewGuid():N}@example.eg", fullName = "Their Colleague", preferredLanguage = "ar", allBranches = false, roleIds = new[] { await RoleAsync(two.OutsiderBranch) },
            branches = new[] { new { branchId = two.OutsiderBranch, isDefault = true } },
        });
        user.Status.Should().Be(201, user.Text);
        var url = $"/api/v1/users/{user.Id}";
        var before = await two.Outsider.GetAsync(url);

        foreach (var branch in new[] { Pharmacy.BranchId, Guid.NewGuid() })
        {
            var refused = await two.Outsider.PutAsync($"{url}/branches", new { branches = new[] { new { branchId = two.OutsiderBranch, isDefault = true }, new { branchId = branch, isDefault = false } } }, before.ETag);
            (refused.Status, refused.Code).Should().Be((404, "ORG.BRANCH_NOT_FOUND"));
        }

        foreach (var role in new[] { await RoleAsync(Pharmacy.BranchId), Guid.NewGuid() })
        {
            var refused = await two.Outsider.PutAsync($"{url}/roles", new { roleIds = new[] { role } }, before.ETag);
            (refused.Status, refused.Code).Should().Be((404, "IDENTITY.ROLE_NOT_FOUND"));
        }

        (await two.Outsider.GetAsync(url)).Text.Should().Be(before.Text);
    }

    private Task<Guid> RoleAsync(Guid branch) => Pharmacy.ScalarAsync<Guid>("SELECT r.id FROM identity.roles r JOIN org.branches b USING (organization_id) WHERE b.id = @b AND r.system_code = 'CASHIER'", ("b", branch));

    [Fact] // US-03-05-AC8, US-03-06-AC10, TS-03-039, TS-03-049
    public async Task The_catalog_refuses_and_hides_what_belongs_to_another_pharmacy()
    {
        var medicine = $"{CatalogData.Medicines}/{two.OutsiderMedicine}";
        var etag = (await two.Outsider.GetAsync(medicine)).ETag;
        async Task<Guid> Theirs(string table) => await Pharmacy.ScalarAsync<Guid>($"SELECT id FROM catalog.{table} WHERE organization_id = @o LIMIT 1", ("o", Pharmacy.OrganizationId));

        var refused = await two.Outsider.PutAsync($"{medicine}/ingredients", new[] { new { activeIngredientId = await Theirs("active_ingredients"), strengthValue = 5, strengthUnit = "mg", sortOrder = 1 } }, etag);
        refused.Status.Should().Be(400, refused.Text);
        refused.Text.Should().Contain("CATALOG.REFERENCE_DATA_NOT_FOUND").And.NotContain("Hidden");

        (await two.Outsider.GetAsync($"{CatalogData.Medicines}/by-barcode/4006381333931")).Code.Should().Be("CATALOG.BARCODE_NOT_FOUND");
        var added = await two.Outsider.PostAsync($"{medicine}/barcodes", new { code = "4006381333931", format = "Gtin" });
        added.Status.Should().Be(201, added.Text);
        var found = await two.Outsider.GetAsync($"{CatalogData.Medicines}/by-barcode/4006381333931");
        found.Text.Should().Contain(two.OutsiderMedicine.ToString());
        (await Pharmacy.Owner.GetAsync($"{CatalogData.Medicines}/by-barcode/4006381333931")).Text.Should().NotContain(two.OutsiderMedicine.ToString());
        await Pharmacy.ExecuteAsync("DELETE FROM catalog.medicine_barcodes WHERE medicine_id = @m", ("m", two.OutsiderMedicine)); // the other tests look for this code
    }

    [Fact] // US-10-18-AC4, US-10-20-AC4, US-10-21-AC4, US-10-22-AC4, US-10-23-AC4: their addresses have no id, so only the own values can be read or changed
    public async Task Settings_and_preferences_of_another_pharmacy_stay_hidden_and_unchanged()
    {
        static int Window(ApiResponse settings) => settings["items"].EnumerateArray().Single(s => s.GetProperty("key").GetString() == "ReturnWindowDays").GetProperty("value").GetInt32();
        const string Settings = "/api/v1/settings/organization", Preferences = "/api/v1/me/preferences";
        (await Pharmacy.Owner.PatchAsync(Settings, new { values = new Dictionary<string, int> { ["ReturnWindowDays"] = 21 } }, (await Pharmacy.Owner.GetAsync(Settings)).ETag)).Status.Should().Be(200);
        (await Pharmacy.Owner.PutAsync(Preferences, new { language = "en", theme = "Dark" })).Status.Should().Be(200);
        var before = (Settings: await Pharmacy.Owner.GetAsync(Settings), Preferences: await Pharmacy.Owner.GetAsync(Preferences));

        var theirs = await two.Outsider.GetAsync(Settings);
        Window(before.Settings).Should().Be(21);
        Window(theirs).Should().Be(14, "it is the default");
        (await two.Outsider.PatchAsync(Settings, new { values = new Dictionary<string, int> { ["ReturnWindowDays"] = 7 } }, theirs.ETag)).Status.Should().Be(200);
        (await two.Outsider.PutAsync(Preferences, new { language = "ar", theme = "Light" })).Status.Should().Be(200);

        (await Pharmacy.Owner.GetAsync(Settings)).Text.Should().Be(before.Settings.Text);
        (await Pharmacy.Owner.GetAsync(Preferences)).Text.Should().Be(before.Preferences.Text);
    }
}

/// <summary>The import adds names and codes that the other tests of the second pharmacy look for, so it has databases of its own.</summary>
public sealed class OtherOrganizationImportTests(TwoPharmacies two) : IClassFixture<TwoPharmacies>
{
    private TestPharmacy Pharmacy => two.Pharmacy;

    [Fact] // US-03-15-AC4, FR-03-045: a code or barcode of the other pharmacy is free here, and its medicine stays as it is
    public async Task An_import_never_touches_a_medicine_of_another_pharmacy()
    {
        await Pharmacy.MedicineAsync(new { code = "ONLY-HERE" });
        var before = await two.ChecksumsAsync();
        using var file = new MultipartFormDataContent
        {
            { new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("code,barcodes,tradeNameEn,category,dosageForm,packSize,baseUnitNameEn,sellingPrice,manufacturer\nONLY-HERE,4006381333931,Imported here,Their category,TABLET,1,tablet,1,Hidden Manufacturer")), "file", "theirs.csv" },
            { new StringContent("false"), "dryRun" }, { new StringContent("true"), "createMissingReferenceData" },
        };

        var job = await two.Outsider.PostAsync("/api/v1/catalog/imports", file, key: CashDrawer.NewKey());

        job.Status.Should().Be(202, job.Text);
        job["counts"].GetProperty("create").GetInt32().Should().Be(1);
        job["newReferenceData"].GetArrayLength().Should().Be(1, "the manufacturer of the other pharmacy is not known here");
        (await two.ChecksumsAsync()).Should().BeEquivalentTo(before);
    }
}
