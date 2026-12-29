using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>The data of shelf labels (US-03-18). The browser draws them: barcode.test.ts and LabelSheet.test.tsx.</summary>
public sealed class CatalogShelfLabelTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private Task<ApiResponse> LabelsAsync(object items, string template = "50x30", TestUser? user = null, Guid? branch = null)
        => (user ?? pharmacy.Owner).PostAsync($"/api/v1/branches/{branch ?? pharmacy.BranchId}/catalog/shelf-labels", new { template, items });

    private static object[] Items(params (Guid Id, int Copies)[] items) => [.. items.Select(i => (object)new { medicineId = i.Id, copies = i.Copies })];

    [Theory] // US-03-18-AC1, AC2, TS-03-094, TS-03-095
    [InlineData("38x25")]
    [InlineData("50x30")]
    public async Task Labels_carry_the_names_the_price_of_the_branch_and_the_primary_barcode(string template)
    {
        var medicine = await pharmacy.MedicineAsync(new { tradeNameEn = Unique("Panadol"), tradeNameAr = "بنادول", strengthText = "500 mg" });
        var plain = await pharmacy.MedicineAsync();
        await pharmacy.Owner.PostAsync($"{Medicines}/{medicine.Id}/barcodes/generate");
        await pharmacy.Owner.PostAsync($"{Medicines}/{medicine.Id}/barcodes", new { code = Unique("PH-").Replace(" ", "", StringComparison.Ordinal), format = "Internal" });
        var current = await pharmacy.Owner.GetAsync($"{Medicines}/{medicine.Id}");
        (await pharmacy.Owner.PutAsync($"/api/v1/branches/{pharmacy.BranchId}/catalog/medicines/{medicine.Id}/price", new { packPrice = 70.5m, reason = "Branch price" }, current.ETag)).Status.Should().Be(200);

        var sheet = await LabelsAsync(Items((plain.Id, 1), (medicine.Id, 3)), template);

        sheet.Status.Should().Be(200, sheet.Text);
        sheet["template"].GetString().Should().Be(template);
        var labels = sheet["labels"].EnumerateArray().ToList();
        labels.Select(l => l.GetProperty("medicineId").GetGuid()).Should().Equal([plain.Id, medicine.Id], "the order of the request is kept");
        JsonElement label = labels[1];
        (label.GetProperty("copies").GetInt32(), label.GetProperty("tradeNameEn").GetString(), label.GetProperty("tradeNameAr").GetString(), label.GetProperty("strengthText").GetString(),
            label.GetProperty("dosageForm").GetProperty("en").GetString(), label.GetProperty("packPrice").GetDecimal())
            .Should().Be((3, medicine["tradeNameEn"].GetString(), "بنادول", "500 mg", "Tablet", 70.5m));
        label.GetProperty("barcode").GetString().Should().Be(current["barcodes"][0].GetProperty("code").GetString()).And.StartWith("20");
        (labels[0].GetProperty("packPrice").GetDecimal(), labels[0].GetProperty("barcode").ValueKind).Should().Be((72m, JsonValueKind.Null), "no override and no barcode");

        // The other branch sells at the price of the organization.
        (await LabelsAsync(Items((medicine.Id, 1)), template, branch: pharmacy.OtherBranchId))["labels"][0].GetProperty("packPrice").GetDecimal().Should().Be(72m);
    }

    [Theory] // US-03-18-AC1, TS-03-094: the date of the branch, not of the server
    [InlineData("2026-12-29T21:59:00Z", "2026-12-29")]
    [InlineData("2026-12-29T22:01:00Z", "2026-12-30")]
    public async Task The_print_date_is_the_date_in_the_branch(string now, string expected)
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        var labels = new ShelfLabels(pharmacy.Factory.Services.GetRequiredService<Db>(), new FixedClock(DateTimeOffset.Parse(now, null)));
        var actor = pharmacy.OwnerActor() with { Branches = [new ActorBranch(pharmacy.BranchId, "CAI01", "Main", "Africa/Cairo", true)] };
        var sheet = await labels.PrepareAsync(actor, pharmacy.BranchId, new ShelfLabelRequest("38x25", [new ShelfLabelItem(medicine, 1)]), CancellationToken.None);
        sheet.Value!.PrintDate.Should().Be(DateOnly.Parse(expected, null));
    }

    [Fact] // US-03-18-AC3, TS-03-096, VR-03-028
    public async Task Too_many_labels_and_inactive_medicines_are_refused()
    {
        var medicines = new List<Guid>();
        for (var i = 0; i < 21; i++)
        {
            medicines.Add((await pharmacy.MedicineAsync()).Id);
        }

        static bool IsLimit(ApiResponse a) => a.Status == 422 && a.Code == "CATALOG.LABEL_LIMIT_EXCEEDED";
        (await LabelsAsync(Items([.. medicines.Take(20).Select(m => (m, 100))]))).Status.Should().Be(200, "2,000 labels are allowed");
        IsLimit(await LabelsAsync(Items([.. medicines.Take(20).Select(m => (m, 100)), (medicines[20], 1)]))).Should().BeTrue("2,001 are not");
        IsLimit(await LabelsAsync(Items((medicines[0], 101)))).Should().BeTrue();
        IsLimit(await LabelsAsync(Items((medicines[0], 0)))).Should().BeTrue();
        IsLimit(await LabelsAsync(Items([.. Enumerable.Range(0, 501).Select(_ => (Guid.NewGuid(), 1))]))).Should().BeTrue();

        (await pharmacy.Owner.PostAsync($"{Medicines}/{medicines[1]}/deactivate", new { reason = "Not sold any more" })).Status.Should().Be(200);
        var inactive = await LabelsAsync(Items((medicines[0], 1), (medicines[1], 1)));
        (inactive.Status, inactive.Code).Should().Be((422, "CATALOG.MEDICINE_INACTIVE"));
        inactive["medicineIds"].EnumerateArray().Select(m => m.GetGuid()).Should().Equal(medicines[1]);
    }

    [Fact] // US-03-18-AC3
    public async Task A_request_that_makes_no_sense_names_its_fields()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        (await LabelsAsync(Items((medicine, 1)), "80x80")).FieldError("template").Should().Be("COMMON.INVALID_ENUM");
        (await LabelsAsync(Items())).FieldError("items").Should().Be("COMMON.REQUIRED");
        (await LabelsAsync(Items((medicine, 1), (medicine, 2)))).FieldError("items[1].medicineId").Should().Be("COMMON.DUPLICATE");
        (await LabelsAsync(new object?[] { null })).FieldError("items[0].copies").Should().Be("COMMON.REQUIRED");
    }

    [Fact] // US-03-18-AC3, AC4, TS-03-096; a medicine of another pharmacy: OtherOrganizationTests
    public async Task Another_branch_and_an_unknown_medicine_give_nothing()
    {
        var medicine = (await pharmacy.MedicineAsync()).Id;
        var cashier = await pharmacy.UserAsync("CASHIER");
        (await LabelsAsync(Items((medicine, 1)), user: cashier)).Status.Should().Be(200);
        (await LabelsAsync(Items((medicine, 1)), user: cashier, branch: pharmacy.OtherBranchId)).Should().Match<ApiResponse>(a => a.Status == 403 && a.Code == "IDENTITY.BRANCH_ACCESS_DENIED");
        var unknown = await LabelsAsync(Items((medicine, 1), (Guid.NewGuid(), 1)));
        (unknown.Status, unknown.Code).Should().Be((404, "CATALOG.MEDICINE_NOT_FOUND"));
        unknown.Text.Should().NotContain(medicine.ToString());
    }
}
