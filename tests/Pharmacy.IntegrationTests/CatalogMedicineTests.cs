using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Creating and updating medicines and their classification (US-03-04, US-03-09).</summary>
public sealed class CatalogMedicineTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    [Fact] // US-03-04-AC1, AC5, TS-03-021, TS-03-025
    public async Task A_medicine_is_created_with_defaults_price_history_and_audit()
    {
        var manager = await pharmacy.UserAsync("MANAGER");

        var created = await manager.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new { tradeNameEn = "Panadol Extra", storageCondition = "Refrigerated2To8C", protectFromLight = true }));

        created.Status.Should().Be(201, created.Text);
        created.ETag.Should().NotBeNullOrEmpty();
        created["code"].GetString().Should().MatchRegex("^MED-[0-9]{6}$");
        created["status"].GetString().Should().Be("Active");
        created["prescriptionClass"].GetString().Should().Be("PrescriptionOnly");
        created["taxCategoryId"].GetGuid().Should().Be(await pharmacy.ScalarAsync<Guid>("SELECT id FROM catalog.tax_categories WHERE is_default"));
        created["price"].GetProperty("packPrice").GetDecimal().Should().Be(72.00m);
        created["price"].GetProperty("effectiveBaseUnitPrice").GetDecimal().Should().Be(3m);
        (await pharmacy.ScalarAsync<long>("SELECT count(*) FROM catalog.medicine_price_history WHERE medicine_id = @m AND change_type = 'Initial' AND new_pack_price = 72", ("m", created.Id))).Should().Be(1);
        (await pharmacy.AuditCountAsync("CATALOG.MEDICINE_CREATED", created.Id)).Should().Be(1);

        var read = await (await pharmacy.UserAsync("CASHIER")).GetAsync($"{Medicines}/{created.Id}");
        read.ETag.Should().Be(created.ETag);
        read["isRefrigerated"].GetBoolean().Should().BeTrue();
        read["protectFromLight"].GetBoolean().Should().BeTrue();
        read["defaultMinStock"].ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await manager.GetAsync($"{Medicines}/{Guid.NewGuid()}")).Code.Should().Be("CATALOG.MEDICINE_NOT_FOUND");
    }

    [Fact] // US-03-04-AC1, TS-03-031
    public async Task Parallel_creations_get_unique_sequential_codes()
    {
        var request = await pharmacy.MedicineRequestAsync();
        var last = int.Parse((await pharmacy.MedicineAsync())["code"].GetString()![4..], System.Globalization.CultureInfo.InvariantCulture);
        var typed = last + 5; // a code typed by a user: the generator must step over it
        await pharmacy.MedicineAsync(new { code = $"MED-{typed:D6}" });

        var created = await Task.WhenAll(Enumerable.Range(0, 20).Select(async i =>
        {
            var copy = request.DeepClone().AsObject();
            copy["tradeNameEn"] = $"Parallel {i}";
            return await pharmacy.Owner.PostAsync(Medicines, copy);
        }));

        created.Should().OnlyContain(r => r.Status == 201);
        var numbers = created.Select(r => int.Parse(r["code"].GetString()![4..], System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        numbers.Should().Equal(Enumerable.Range(last + 1, 21).Where(n => n != typed));
    }

    [Fact] // US-03-04-AC2, TS-03-022
    public async Task A_code_is_unique_without_regard_to_case()
    {
        await pharmacy.MedicineAsync(new { code = "ABC-1" });

        (await pharmacy.Owner.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new { code = "abc-1" }))).Code.Should().Be("CATALOG.CODE_DUPLICATE");
        (await pharmacy.Owner.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new { code = "MED 1" }))).FieldError("code").Should().Be("CATALOG.CODE_INVALID");
    }

    [Fact] // US-03-04-AC3, TS-03-023
    public async Task Updates_are_protected_by_the_etag()
    {
        var medicine = await pharmacy.MedicineAsync();
        var url = $"{Medicines}/{medicine.Id}";
        var request = medicine.UpdateRequest(new { genericName = "Paracetamol" });

        var results = await Task.WhenAll(pharmacy.Owner.PutAsync(url, request, medicine.ETag), pharmacy.Owner.PutAsync(url, request, medicine.ETag));

        results.Select(r => r.Status).Should().BeEquivalentTo([200, 412]);
        results.Single(r => r.Status == 200).ETag.Should().NotBe(medicine.ETag);
        (await pharmacy.Owner.PutAsync(url, request)).Code.Should().Be("COMMON.PRECONDITION_REQUIRED");
        (await pharmacy.Owner.GetAsync(url))["genericName"].GetString().Should().Be("Paracetamol");
    }

    [Theory] // US-03-04-AC6, TS-03-026
    [InlineData("packSize", 0, "COMMON.OUT_OF_RANGE")]
    [InlineData("packSize", 1, null)]
    [InlineData("packSize", 10000, null)]
    [InlineData("packSize", 10001, "COMMON.OUT_OF_RANGE")]
    [InlineData("defaultMinStock", -1, "COMMON.OUT_OF_RANGE")]
    [InlineData("defaultMinStock", 0, null)]
    [InlineData("defaultMinStock", 1000000, null)]
    [InlineData("defaultMinStock", 1000001, "COMMON.OUT_OF_RANGE")]
    [InlineData("prescriptionClass", "otc", "COMMON.INVALID_ENUM")]
    [InlineData("storageCondition", "Cold", "COMMON.INVALID_ENUM")]
    [InlineData("tradeNameEn", " ", "COMMON.REQUIRED")]
    [InlineData("baseUnitNameEn", null, "COMMON.REQUIRED")]
    public async Task Field_boundaries(string field, object? value, string? code)
    {
        var response = await pharmacy.Owner.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new Dictionary<string, object?> { [field] = value }));

        response.Status.Should().Be(code is null ? 201 : 400);
        response.FieldError(field).Should().Be(code);
    }

    [Fact] // US-03-04-AC6: all errors together
    public async Task Every_invalid_field_is_reported()
    {
        var response = await pharmacy.Owner.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new { packSize = 0, defaultMinStock = -1, tradeNameEn = new string('x', 201), price = new { packPrice = 0 } }));

        (response.FieldError("packSize"), response.FieldError("defaultMinStock"), response.FieldError("tradeNameEn"), response.FieldError("price.packPrice"))
            .Should().Be(("COMMON.OUT_OF_RANGE", "COMMON.OUT_OF_RANGE", "COMMON.MAX_LENGTH", "CATALOG.PRICE_INVALID"));
    }

    [Fact] // US-03-04-AC7, TS-03-027
    public async Task A_possible_duplicate_needs_confirmation()
    {
        var first = await pharmacy.MedicineAsync(new { tradeNameEn = "Cataflam Rapid", strengthText = "500 mg / 65 mg" });
        var second = await pharmacy.MedicineRequestAsync(new { tradeNameEn = "CATAFLAM  rapid", strengthText = "500 MG / 65 mg" });

        var refused = await pharmacy.Owner.PostAsync(Medicines, second);
        refused.Status.Should().Be(409);
        refused.Code.Should().Be("CATALOG.POSSIBLE_DUPLICATE");
        refused["matches"][0].GetProperty("id").GetGuid().Should().Be(first.Id);
        refused["matches"][0].GetProperty("code").GetString().Should().Be(first["code"].GetString());

        second["strengthText"] = "250 mg";
        (await pharmacy.Owner.PostAsync(Medicines, second)).Status.Should().Be(201, "another strength is another medicine");
        second["strengthText"] = "500 mg / 65 mg";
        second["confirmDuplicate"] = true;
        (await pharmacy.Owner.PostAsync(Medicines, second)).Status.Should().Be(201);
    }

    [Fact] // US-03-01-AC4, TS-03-004, US-03-04-AC10 (reference ids)
    public async Task Inactive_reference_data_stays_on_medicines_but_is_not_newly_assigned()
    {
        var manufacturer = (await pharmacy.Owner.PostAsync(Manufacturers, new { nameEn = Unique("Maker") })).Id;
        var medicine = await pharmacy.MedicineAsync(new { manufacturerId = manufacturer });
        (await pharmacy.Owner.PostAsync($"{Manufacturers}/{manufacturer}/deactivate")).Status.Should().Be(200);

        (await pharmacy.Owner.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new { manufacturerId = manufacturer }))).FieldError("manufacturerId").Should().Be("CATALOG.REFERENCE_DATA_INACTIVE");
        (await pharmacy.Owner.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new { categoryId = Guid.NewGuid() }))).FieldError("categoryId").Should().Be("CATALOG.REFERENCE_DATA_NOT_FOUND");

        var updated = await pharmacy.Owner.PutAsync($"{Medicines}/{medicine.Id}", medicine.UpdateRequest(new { genericName = "x" }), medicine.ETag);
        updated.Status.Should().Be(200);
        updated["manufacturerId"].GetGuid().Should().Be(manufacturer);
        (await pharmacy.Owner.DeleteAsync($"{Manufacturers}/{manufacturer}")).Code.Should().Be("CATALOG.REFERENCE_DATA_IN_USE");
    }

    [Theory] // FR-03-004, VR-03-004: the item is deleted after it was checked and before the medicine is stored
    [InlineData("categoryId", "medicine_categories", false)]
    [InlineData("manufacturerId", "manufacturers", false)]
    [InlineData("manufacturerId", "manufacturers", true)]
    [InlineData("ingredients[0].activeIngredientId", "active_ingredients", false)]
    [InlineData("ingredients[0].activeIngredientId", "active_ingredients", true)]
    public async Task Reference_data_deleted_at_the_moment_of_saving_is_refused(string field, string table, bool update)
    {
        var id = table switch
        {
            "medicine_categories" => await pharmacy.CategoryAsync(),
            "active_ingredients" => await pharmacy.IngredientAsync(),
            _ => (await pharmacy.Owner.PostAsync(CatalogData.Manufacturers, new { nameEn = CatalogData.Unique("Maker") })).Id,
        };
        var ingredients = new[] { new { activeIngredientId = id, strengthValue = 5, strengthUnit = "mg" } };
        object changes = table switch { "medicine_categories" => new { categoryId = id }, "active_ingredients" => new { ingredients }, _ => new { manufacturerId = id } };
        var medicine = await pharmacy.MedicineAsync();
        var request = await pharmacy.MedicineRequestAsync(changes);
        Task<ApiResponse>? saving = null;

        await pharmacy.Factory.Services.GetRequiredService<Db>().TransactAsync(async s =>
        {
            await s.ExecuteAsync($"DELETE FROM catalog.{table} WHERE id = @id", ("id", id));
            saving = !update ? pharmacy.Owner.PostAsync(CatalogData.Medicines, request)
                : table == "active_ingredients" ? pharmacy.Owner.PutAsync($"{CatalogData.Medicines}/{medicine.Id}/ingredients", ingredients, medicine.ETag)
                : pharmacy.Owner.PutAsync($"{CatalogData.Medicines}/{medicine.Id}", medicine.UpdateRequest(changes), medicine.ETag);
            for (var i = 0; i < 1000 && !await pharmacy.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock')"); i++)
            {
            }

            return Result.Success();
        });

        var refused = await saving!;
        refused.FieldError(field).Should().Be("CATALOG.REFERENCE_DATA_NOT_FOUND", refused.Text);
    }

    [Fact] // US-03-04-AC8, US-03-09-AC1, TS-03-028, TS-03-058
    public async Task Creating_a_classified_medicine_needs_the_classify_permission()
    {
        var manager = await pharmacy.UserAsync("MANAGER");
        foreach (var requested in new[] { "OTC", "Controlled" })
        {
            var response = await manager.PostAsync(Medicines, await pharmacy.MedicineRequestAsync(new { prescriptionClass = requested }));
            response.Status.Should().Be(403);
            response.Code.Should().Be("CATALOG.CLASSIFY_PERMISSION_REQUIRED");
        }

        (await pharmacy.MedicineAsync(new { prescriptionClass = "OTC" }))["prescriptionClass"].GetString().Should().Be("OTC");
    }

    [Fact] // US-03-09-AC2, AC3, TS-03-059, TS-03-060
    public async Task The_classification_changes_only_through_its_own_operation()
    {
        var medicine = await pharmacy.MedicineAsync();
        var url = $"{Medicines}/{medicine.Id}";

        var general = await pharmacy.Owner.PutAsync(url, medicine.UpdateRequest(new { prescriptionClass = "OTC" }), medicine.ETag);
        general.Status.Should().Be(422);
        general.Code.Should().Be("CATALOG.USE_CLASSIFICATION_ENDPOINT");

        (await pharmacy.Owner.PutAsync(url + "/classification", new { prescriptionClass = "Controlled", reason = "ab" }, medicine.ETag)).FieldError("reason").Should().Be("COMMON.REQUIRED");
        (await pharmacy.Owner.PutAsync(url + "/classification", new { prescriptionClass = "X", reason = "test" }, medicine.ETag)).FieldError("prescriptionClass").Should().Be("COMMON.INVALID_ENUM");
        (await pharmacy.Owner.PutAsync(url + "/classification", new { prescriptionClass = "Controlled", reason = "test" })).Status.Should().Be(428);

        var changed = await pharmacy.Owner.PutAsync(url + "/classification", new { prescriptionClass = "Controlled", reason = "Ministry list" }, medicine.ETag);
        changed["prescriptionClass"].GetString().Should().Be("Controlled");
        changed.ETag.Should().NotBe(medicine.ETag);
        (await pharmacy.ScalarAsync<string>("SELECT (before_json->>'prescriptionClass') || '>' || (after_json->>'prescriptionClass') || ':' || (after_json->>'reason') FROM platform.audit_logs WHERE action = 'CATALOG.MEDICINE_REGULATORY_FLAGS_CHANGED' AND entity_id = @id", ("id", medicine.Id)))
            .Should().Be("PrescriptionOnly>Controlled:Ministry list");
    }

    [Theory] // US-03-04-AC4 and edge case, TS-03-024
    [InlineData(10, 0, false)]
    [InlineData(0, 1, false)]
    [InlineData(0, 0, true)]
    public async Task The_pack_size_is_fixed_while_there_is_stock(long onHand, long reserved, bool allowed)
    {
        var medicine = await pharmacy.MedicineAsync();
        var service = new MedicineService(pharmacy.Factory.Services.GetRequiredService<Db>(), new FixedStock(onHand, reserved));
        var input = new MedicineInput { TradeNameEn = "Changed", CategoryId = medicine["categoryId"].GetGuid(), DosageFormId = medicine["dosageFormId"].GetGuid(), PackSize = 20, BaseUnitNameEn = "tablet", AllowSplitPack = true };

        var result = await service.UpdateAsync(pharmacy.OwnerActor(), medicine.Id, input, medicine.ETag, CancellationToken.None);

        result.Error?.Code.Should().Be("CATALOG.PACK_SIZE_CHANGE_BLOCKED");
        result.IsSuccess.Should().Be(allowed);
        (await pharmacy.AuditCountAsync("CATALOG.PACK_SIZE_CHANGED", medicine.Id)).Should().Be(allowed ? 1 : 0);
        (await pharmacy.Owner.GetAsync($"{Medicines}/{medicine.Id}"))["packSize"].GetInt32().Should().Be(allowed ? 20 : 24);
    }

    [Fact] // US-03-04 edge case, SPEC-03 §13.3
    public async Task Disabling_split_packs_clears_the_explicit_unit_price()
    {
        var medicine = await pharmacy.MedicineAsync(new { price = new { packPrice = 72, baseUnitPrice = 3.5 } });
        medicine["price"].GetProperty("effectiveBaseUnitPrice").GetDecimal().Should().Be(3.5m);

        var updated = await pharmacy.Owner.PutAsync($"{Medicines}/{medicine.Id}", medicine.UpdateRequest(new { allowSplitPack = false }), medicine.ETag);

        updated.Status.Should().Be(200, updated.Text);
        updated["price"].GetProperty("baseUnitPrice").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        updated["price"].GetProperty("effectiveBaseUnitPrice").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        (await pharmacy.ScalarAsync<string>("SELECT reason FROM catalog.medicine_price_history WHERE medicine_id = @m AND change_type = 'Change'", ("m", medicine.Id))).Should().Be("Split pack disabled");
    }
}
