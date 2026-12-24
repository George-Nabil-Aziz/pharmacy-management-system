using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.Modules.Catalog.Contracts;

namespace Pharmacy.IntegrationTests;

internal sealed class FixedStock(long onHand, long reserved) : IMedicineStockProbe
{
    public Task<MedicineStock> GetStockAsync(DbTransaction transaction, Guid organizationId, Guid medicineId, CancellationToken cancellationToken)
        => Task.FromResult(new MedicineStock(onHand, reserved));
}

/// <summary>Creates catalog records through the API as the owner, for tests of the catalog and of modules that need medicines.</summary>
internal static class CatalogData
{
    public const string Medicines = "/api/v1/catalog/medicines";
    public const string Categories = "/api/v1/catalog/categories";
    public const string Manufacturers = "/api/v1/catalog/manufacturers";
    public const string ActiveIngredients = "/api/v1/catalog/active-ingredients";

    /// <summary>A name no other test uses.</summary>
    public static string Unique(string name) => $"{name} {Guid.NewGuid():N}"[..Math.Min(60, name.Length + 13)];

    public static async Task<Guid> CategoryAsync(this TestPharmacy pharmacy, string? name = null, Guid? parentId = null)
        => Created(await pharmacy.Owner.PostAsync(Categories, new { nameEn = name ?? Unique("Category"), parentId })).Id;

    public static async Task<Guid> IngredientAsync(this TestPharmacy pharmacy, string? nameEn = null, string? nameAr = null)
        => Created(await pharmacy.Owner.PostAsync(ActiveIngredients, new { nameEn = nameEn ?? Unique("Ingredient"), nameAr })).Id;

    public static Task<Guid> DosageFormAsync(this TestPharmacy pharmacy, string code = "TABLET")
        => pharmacy.ScalarAsync<Guid>("SELECT id FROM catalog.dosage_forms WHERE organization_id = @o AND code = @c", ("o", pharmacy.OrganizationId), ("c", code));

    /// <summary>A valid create request; properties of <paramref name="overrides"/> replace the defaults (null removes one).</summary>
    public static async Task<JsonObject> MedicineRequestAsync(this TestPharmacy pharmacy, object? overrides = null)
    {
        var request = new JsonObject
        {
            ["tradeNameEn"] = Unique("Medicine"),
            ["packSize"] = 24,
            ["baseUnitNameEn"] = "tablet",
            ["allowSplitPack"] = true,
            ["price"] = new JsonObject { ["packPrice"] = 72.00m },
        };
        foreach (var (name, value) in JsonSerializer.SerializeToNode(overrides ?? new { }, JsonSerializerOptions.Web)!.AsObject())
        {
            request[name] = value?.DeepClone();
        }

        request["categoryId"] ??= await pharmacy.CategoryAsync();
        request["dosageFormId"] ??= await pharmacy.DosageFormAsync();
        return request;
    }

    public static async Task<ApiResponse> MedicineAsync(this TestPharmacy pharmacy, object? overrides = null)
        => Created(await pharmacy.Owner.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(overrides)));

    /// <summary>The update request that repeats the medicine as it is, with some properties replaced.</summary>
    public static JsonObject UpdateRequest(this ApiResponse medicine, object overrides)
    {
        var request = JsonSerializer.SerializeToNode(medicine.Body)!.AsObject();
        foreach (var (name, value) in JsonSerializer.SerializeToNode(overrides, JsonSerializerOptions.Web)!.AsObject())
        {
            request[name] = value?.DeepClone();
        }

        return request;
    }

    public static string? FieldError(this ApiResponse response, string field)
        => response.Status == 400 && response["errors"].TryGetProperty(field, out var codes) ? codes[0].GetString() : null;

    /// <summary>For tests that call a service directly, to replace one of its dependencies.</summary>
    public static Actor OwnerActor(this TestPharmacy pharmacy)
        => new(pharmacy.OwnerId, pharmacy.OrganizationId, Guid.NewGuid(), "Owner", new HashSet<string>(), new HashSet<string>(), true, [], false);

    private static ApiResponse Created(ApiResponse response)
    {
        response.Status.Should().Be(201, response.Text);
        return response;
    }
}
