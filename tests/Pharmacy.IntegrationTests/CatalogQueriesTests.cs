using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.Modules.Catalog.Contracts;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>What other modules get from the catalog (US-03-19).</summary>
public sealed class CatalogQueriesTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private ICatalogQueries Catalog => pharmacy.Factory.Services.GetRequiredService<ICatalogQueries>();

    [Fact] // US-03-19-AC1, TS-03-098
    public async Task Medicines_are_returned_with_everything_a_sale_and_a_stock_module_need()
    {
        var ingredient = await pharmacy.IngredientAsync("Insulin glargine");
        var tax = (await pharmacy.Owner.PostAsync("/api/v1/catalog/tax-categories", new { code = "Q14", nameEn = "14%", ratePercent = 14 })).Id;
        var medicine = await pharmacy.MedicineAsync(new
        {
            tradeNameEn = "Lantus", tradeNameAr = "لانتوس", packSize = 5, baseUnitNameEn = "pen", prescriptionClass = "Controlled", storageCondition = "Refrigerated2To8C", defaultMinStock = 10,
            taxCategoryId = tax, ingredients = new[] { new { activeIngredientId = ingredient, strengthValue = 100, strengthUnit = "IU/mL" } }, barcodes = new[] { new { code = "PEN-1", format = "Internal" } },
        });
        var plain = await pharmacy.MedicineAsync(new { prescriptionClass = "OTC", allowSplitPack = false });
        (await pharmacy.Owner.PutAsync($"/api/v1/branches/{pharmacy.BranchId}/catalog/medicines/{medicine.Id}/price", new { packPrice = 100, reason = "test" }, medicine.ETag)).Status.Should().Be(200);

        var found = await Catalog.GetMedicinesAsync(pharmacy.OrganizationId, pharmacy.BranchId, [medicine.Id, plain.Id, Guid.NewGuid()], null, CancellationToken.None);

        found.Should().HaveCount(2);
        var lantus = found[medicine.Id];
        (lantus.TradeNameEn, lantus.TradeNameAr, lantus.StrengthText, lantus.DosageFormNameEn, lantus.BaseUnitNameEn).Should().Be(("Lantus", "لانتوس", "100 IU/mL", "Tablet", "pen"));
        (lantus.IsActive, lantus.RequiresPrescription, lantus.IsControlled, lantus.IsRefrigerated).Should().Be((true, true, true, true));
        (lantus.PackSize, lantus.AllowSplitPack, lantus.DefaultMinStock, lantus.TaxCategoryId, lantus.TaxRatePercent).Should().Be((5, true, 10, tax, 14m));
        (lantus.PackPrice, lantus.BaseUnitPrice).Should().Be((100m, 20m));
        lantus.ActiveIngredients.Should().Equal(new CatalogIngredient(ingredient, "Insulin glargine", null, 100, "IU/mL"));
        var other = found[plain.Id];
        (other.RequiresPrescription, other.IsControlled, other.IsRefrigerated, other.BaseUnitPrice, other.ActiveIngredients.Count).Should().Be((false, false, false, null, 0));

        (await Catalog.GetMedicinesAsync(pharmacy.OrganizationId, null, [medicine.Id], null, CancellationToken.None))[medicine.Id].PackPrice.Should().Be(72);
        (await Catalog.GetMedicinesAsync(Guid.NewGuid(), null, [medicine.Id], null, CancellationToken.None)).Should().BeEmpty("the organization is part of every query");

        (await Catalog.FindByBarcodeAsync(pharmacy.OrganizationId, " pen-1 ", CancellationToken.None)).Should().Be(medicine.Id);
        (await Catalog.FindByBarcodeAsync(pharmacy.OrganizationId, "PEN-2", CancellationToken.None)).Should().BeNull();
    }

    [Fact] // US-03-19-AC1, AC4, TS-03-098, TS-03-101
    public async Task The_effective_data_is_available_by_id_and_barcode_without_cost_for_a_cashier()
    {
        var medicine = await pharmacy.MedicineAsync(new { barcodes = new[] { new { code = "EFF-1", format = "Internal" } } });
        await pharmacy.ExecuteAsync("UPDATE catalog.medicines SET last_purchase_cost = 2.5, last_purchase_cost_at = now() WHERE id = @id", ("id", medicine.Id));
        var url = $"/api/v1/branches/{pharmacy.BranchId}/catalog/medicines";
        var cashier = await pharmacy.UserAsync("CASHIER");

        var byId = await cashier.GetAsync($"{url}/{medicine.Id}/effective");
        var byBarcode = await cashier.GetAsync($"{url}/by-barcode/eff-1/effective");
        byBarcode.Text.Should().Be(byId.Text);
        byId["packPrice"].GetDecimal().Should().Be(72);
        byId.Text.Should().NotContain("lastPurchaseCost");
        (await pharmacy.Owner.GetAsync($"{url}/{medicine.Id}/effective"))["lastPurchaseCost"].GetDecimal().Should().Be(2.5m);

        (await cashier.GetAsync($"{url}/{Guid.NewGuid()}/effective")).Code.Should().Be("CATALOG.MEDICINE_NOT_FOUND");
        (await cashier.GetAsync($"{url}/by-barcode/nothing/effective")).Code.Should().Be("CATALOG.BARCODE_NOT_FOUND");
        (await cashier.GetAsync($"/api/v1/branches/{pharmacy.OtherBranchId}/catalog/medicines/{medicine.Id}/effective")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
    }

    [Fact] // US-03-19-AC2, TS-03-099
    public async Task Only_a_later_receipt_changes_the_last_purchase_cost()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        var posted = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(2));
        async Task<decimal?> RecordAsync(decimal cost, DateTimeOffset at, bool commit = true)
        {
            await using var connection = new NpgsqlConnection(pharmacy.ConnectionString);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await pharmacy.Factory.Services.GetRequiredService<ICatalogPurchaseCosts>().RecordAsync(transaction, pharmacy.OrganizationId, at, new Dictionary<Guid, decimal> { [medicine] = cost }, CancellationToken.None);
            await (commit ? transaction.CommitAsync() : transaction.RollbackAsync());
            return (await Catalog.GetMedicinesAsync(pharmacy.OrganizationId, null, [medicine], null, CancellationToken.None))[medicine].LastPurchaseCost;
        }

        (await RecordAsync(2.5m, posted, commit: false)).Should().BeNull("it belongs to the transaction of the receipt");
        (await RecordAsync(2.5m, posted)).Should().Be(2.5m);
        (await RecordAsync(9m, posted)).Should().Be(2.5m, "the same receipt again");
        (await RecordAsync(9m, posted.AddDays(-1))).Should().Be(2.5m, "an older receipt");
        (await RecordAsync(3.1234m, posted.AddDays(1))).Should().Be(3.1234m);
    }

    [Fact] // the caller's transaction is used, so a sale reads what it has just locked or changed
    public async Task Queries_join_the_transaction_of_the_caller()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        await using var connection = new NpgsqlConnection(pharmacy.ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using (var update = new NpgsqlCommand("UPDATE catalog.medicine_prices SET pack_price = 5 WHERE medicine_id = @m", connection, transaction))
        {
            update.Parameters.AddWithValue("m", medicine);
            await update.ExecuteNonQueryAsync();
        }

        (await Catalog.GetMedicinesAsync(pharmacy.OrganizationId, null, [medicine], transaction, CancellationToken.None))[medicine].PackPrice.Should().Be(5);
        (await Catalog.GetMedicinesAsync(pharmacy.OrganizationId, null, [medicine], null, CancellationToken.None))[medicine].PackPrice.Should().Be(72);
    }
}
