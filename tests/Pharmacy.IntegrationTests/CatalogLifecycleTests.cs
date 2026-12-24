using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Deactivate, reactivate and delete (US-03-10).</summary>
public sealed class CatalogLifecycleTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    [Fact] // US-03-10-AC1, AC3, TS-03-062, TS-03-064
    public async Task A_medicine_is_deactivated_with_a_reason_and_reactivated()
    {
        var manager = await pharmacy.UserAsync("MANAGER");
        var medicine = await pharmacy.MedicineAsync();
        var url = $"{Medicines}/{medicine.Id}";

        (await manager.PostAsync(url + "/deactivate", new { reason = "x" })).FieldError("reason").Should().Be("COMMON.REQUIRED");
        var inactive = await manager.PostAsync(url + "/deactivate", new { reason = "Discontinued" });
        inactive.Status.Should().Be(200, inactive.Text);
        (inactive["status"].GetString(), inactive["deactivationReason"].GetString()).Should().Be(("Inactive", "Discontinued"));
        inactive.ETag.Should().NotBe(medicine.ETag);
        (await manager.PostAsync(url + "/deactivate", new { reason = "Again" }))["deactivationReason"].GetString().Should().Be("Discontinued", "it was already inactive");
        (await pharmacy.AuditCountAsync("CATALOG.MEDICINE_DEACTIVATED", medicine.Id)).Should().Be(1);

        var active = await manager.PostAsync(url + "/reactivate");
        (active["status"].GetString(), active["deactivatedAt"].ValueKind).Should().Be(("Active", System.Text.Json.JsonValueKind.Null));
        (await pharmacy.AuditCountAsync("CATALOG.MEDICINE_REACTIVATED", medicine.Id)).Should().Be(1);
        (await manager.PostAsync($"{Medicines}/{Guid.NewGuid()}/reactivate")).Code.Should().Be("CATALOG.MEDICINE_NOT_FOUND");
    }

    [Fact] // US-03-10-AC2, TS-03-063
    public async Task Existing_stock_must_be_acknowledged()
    {
        var medicine = await pharmacy.MedicineAsync();
        var service = new MedicineLifecycleService(pharmacy.Factory.Services.GetRequiredService<Db>(), new FixedStock(5, 0));

        (await service.DeactivateAsync(pharmacy.OwnerActor(), medicine.Id, "Discontinued", false, CancellationToken.None)).Error!.Code.Should().Be("CATALOG.MEDICINE_HAS_STOCK");
        (await pharmacy.Owner.GetAsync($"{Medicines}/{medicine.Id}"))["status"].GetString().Should().Be("Active");
        (await service.DeactivateAsync(pharmacy.OwnerActor(), medicine.Id, "Discontinued", true, CancellationToken.None)).Value!.Status.Should().Be("Inactive");
    }

    [Fact] // US-03-10-AC3, TS-03-064, SPEC-03 §13.3
    public async Task Only_an_unreferenced_medicine_can_be_deleted()
    {
        // Stands for a table of another module, which always has this foreign key.
        await pharmacy.ExecuteAsync("CREATE TABLE public.test_lines (organization_id uuid, medicine_id uuid, FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id))");
        var ingredient = await pharmacy.IngredientAsync();
        var used = await pharmacy.MedicineAsync();
        await pharmacy.ExecuteAsync("INSERT INTO public.test_lines VALUES (@o, @m)", ("o", pharmacy.OrganizationId), ("m", used.Id));
        var unused = await pharmacy.MedicineAsync(new
        {
            ingredients = new[] { new { activeIngredientId = ingredient, strengthValue = 1, strengthUnit = "mg" } }, barcodes = new[] { new { code = "DEL-1", format = "Internal" } },
        });

        var refused = await pharmacy.Owner.DeleteAsync($"{Medicines}/{used.Id}");
        refused.Status.Should().Be(409);
        refused.Code.Should().Be("CATALOG.MEDICINE_IN_USE");
        (await pharmacy.AuditCountAsync("CATALOG.MEDICINE_DELETED", used.Id)).Should().Be(0);

        (await pharmacy.Owner.DeleteAsync($"{Medicines}/{unused.Id}")).Status.Should().Be(204);
        (await pharmacy.Owner.GetAsync($"{Medicines}/{unused.Id}")).Status.Should().Be(404);
        (await pharmacy.ScalarAsync<long>("SELECT (SELECT count(*) FROM catalog.medicine_price_history WHERE medicine_id = @m) + (SELECT count(*) FROM catalog.medicine_barcodes WHERE medicine_id = @m)", ("m", unused.Id))).Should().Be(0);
        (await pharmacy.ScalarAsync<string>("SELECT before_json->>'code' FROM platform.audit_logs WHERE action = 'CATALOG.MEDICINE_DELETED' AND entity_id = @m", ("m", unused.Id))).Should().Be(unused["code"].GetString());
    }
}
