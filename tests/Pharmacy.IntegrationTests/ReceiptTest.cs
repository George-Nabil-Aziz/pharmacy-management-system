using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.IntegrationTests;

/// <summary>Base of the goods receipt tests. Like every test that touches stock it ends with the check of the ledger.</summary>
public abstract class ReceiptTest(TestPharmacy pharmacy) : InventoryTest(pharmacy)
{
    protected string Receipts { get; } = $"/api/v1/branches/{pharmacy.BranchId}/goods-receipts";

    protected DateOnly Today { get; private set; }

    /// <summary>May create and post, but not override the shelf life or reverse.</summary>
    protected TestUser Keeper { get; private set; } = null!;

    protected TestUser Manager { get; private set; } = null!;

    protected Guid Supplier { get; private set; }

    public override async Task InitializeAsync()
    {
        Today = (await Pharmacy.StockContextAsync()).BusinessDate;
        Keeper = await Pharmacy.UserAsync(SystemRoles.Inventory);
        Manager = await Pharmacy.UserAsync(SystemRoles.Manager);
        Supplier = await SupplierAsync();
    }

    protected async Task<Guid> SupplierAsync() => Ok(await Pharmacy.Owner.PostAsync("/api/v1/suppliers", new { nameEn = $"Supplier {Guid.NewGuid():N}" }), 201).Id;

    protected Task DeactivateSupplierAsync(Guid supplier) => Pharmacy.Owner.PostAsync($"/api/v1/suppliers/{supplier}/deactivate", new { reason = "No longer delivers" });

    protected async Task<Guid> MedicineAsync(int packSize = 20) => (await Pharmacy.MedicineAsync(new { packSize })).Id;

    /// <summary>10 + 1 packs at 102.00 with 5% discount, unless said otherwise.</summary>
    protected object Line(Guid medicine, string batch = "B1", string? expiry = null, int paid = 10, int bonus = 1, decimal cost = 102.00m, decimal discount = 5, string? reason = null) => new
    {
        medicineId = medicine, batchNumber = batch, expiryDate = expiry ?? Date(Today.AddYears(2)), paidPacks = paid, bonusPacks = bonus, unitCostPerPack = cost, discountPercent = discount, shelfLifeOverrideReason = reason,
    };

    protected static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    protected object Receipt(params object[] lines) => Receipt(Supplier, lines);

    protected object Receipt(Guid supplier, params object[] lines) => new { supplierId = supplier, supplierDeliveryNoteNumber = "DN-5531", supplierDeliveryDate = Date(Today), lines };

    protected async Task<ApiResponse> DraftAsync(params object[] lines) => Ok(await Keeper.PostAsync(Receipts, Receipt(lines)), 201);

    protected static ApiResponse Ok(ApiResponse response, int status = 200)
    {
        response.Status.Should().Be(status, response.Text);
        return response;
    }

    protected static JsonElement[] Lines(ApiResponse receipt) => [.. receipt["lines"].EnumerateArray()];

    /// <summary>Codes of a field in <c>errors</c>, for any status.</summary>
    protected static string[] Codes(ApiResponse response, string field)
        => response["errors"].TryGetProperty(field, out var codes) ? [.. codes.EnumerateArray().Select(c => c.GetString()!)] : [];

    protected async Task<ApiResponse> ReadAsync(Guid receipt) => Ok(await Pharmacy.Owner.GetAsync($"{Receipts}/{receipt}"));

    protected async Task SetAsync(string url, string key, object value)
    {
        var etag = (await Pharmacy.Owner.GetAsync(url)).ETag;
        Ok(await Pharmacy.Owner.PatchAsync(url, new { values = new Dictionary<string, object> { [key] = value } }, etag));
    }
}
