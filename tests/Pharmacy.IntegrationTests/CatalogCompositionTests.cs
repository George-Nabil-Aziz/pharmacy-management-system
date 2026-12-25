using FluentAssertions;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Active-ingredient composition (US-03-05).</summary>
public sealed class CatalogCompositionTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static object Row(Guid ingredient, decimal value, string unit = "mg", int? sortOrder = null) => new { activeIngredientId = ingredient, strengthValue = value, strengthUnit = unit, sortOrder };

    private Task<ApiResponse> PutAsync(ApiResponse medicine, params object[] rows)
        => pharmacy.Owner.PutAsync($"{Medicines}/{medicine.Id}/ingredients", rows, medicine.ETag);

    [Fact] // US-03-05-AC1, AC2, AC6, TS-03-032, TS-03-033, TS-03-037
    public async Task The_composition_is_replaced_and_composes_the_strength_text()
    {
        var (paracetamol, caffeine) = (await pharmacy.IngredientAsync(), await pharmacy.IngredientAsync());
        var medicine = await pharmacy.MedicineAsync();

        var composed = await PutAsync(medicine, Row(caffeine, 65, sortOrder: 2), Row(paracetamol, 500, sortOrder: 1));
        composed.Status.Should().Be(200, composed.Text);
        composed.ETag.Should().NotBe(medicine.ETag);
        composed["ingredients"].EnumerateArray().Select(i => i.GetProperty("activeIngredientId").GetGuid()).Should().Equal(paracetamol, caffeine);
        composed["strengthText"].GetString().Should().Be("500 mg / 65 mg");

        var changed = await PutAsync(composed, Row(paracetamol, 250));
        changed["strengthText"].GetString().Should().Be("250 mg", "the old composed text would be wrong");
        var empty = await PutAsync(changed);
        empty.Status.Should().Be(200);
        empty["ingredients"].GetArrayLength().Should().Be(0);

        var withText = await pharmacy.MedicineAsync(new { strengthText = "500/65 mg", ingredients = new[] { Row(paracetamol, 1) } });
        (await PutAsync(withText, Row(paracetamol, 500)))["strengthText"].GetString().Should().Be("500/65 mg");
    }

    [Fact] // US-03-05-AC3, AC4, TS-03-034, TS-03-035
    public async Task Invalid_rows_are_refused_and_nothing_changes()
    {
        var ingredient = await pharmacy.IngredientAsync();
        var medicine = await pharmacy.MedicineAsync(new { ingredients = new[] { Row(ingredient, 500) } });

        (await PutAsync(medicine, Row(ingredient, 500), Row(ingredient, 250))).FieldError("ingredients").Should().Be("CATALOG.INGREDIENT_DUPLICATE");
        (await PutAsync(medicine, [.. Enumerable.Range(0, 11).Select(_ => Row(Guid.NewGuid(), 1))])).FieldError("ingredients").Should().Be("CATALOG.INGREDIENT_LIMIT_EXCEEDED");
        (await PutAsync(medicine, Row(ingredient, 0))).FieldError("ingredients[0].strengthValue").Should().Be("COMMON.OUT_OF_RANGE");
        (await PutAsync(medicine, Row(ingredient, 1, "grams"))).FieldError("ingredients[0].strengthUnit").Should().Be("COMMON.INVALID_ENUM");
        (await PutAsync(medicine, Row(Guid.NewGuid(), 1))).FieldError("ingredients[0].activeIngredientId").Should().Be("CATALOG.REFERENCE_DATA_NOT_FOUND");

        var after = await pharmacy.Owner.GetAsync($"{Medicines}/{medicine.Id}");
        after.ETag.Should().Be(medicine.ETag);
        after["ingredients"][0].GetProperty("strengthValue").GetDecimal().Should().Be(500);
    }

    [Fact] // US-03-05-AC5, TS-03-036, US-03-01-AC5, TS-03-005
    public async Task An_inactive_ingredient_stays_where_it_is_but_is_not_added()
    {
        var (used, unused) = (await pharmacy.IngredientAsync(), await pharmacy.IngredientAsync());
        var medicine = await pharmacy.MedicineAsync(new { ingredients = new[] { Row(used, 10) } });
        var other = await pharmacy.MedicineAsync();
        (await pharmacy.Owner.PostAsync($"{ActiveIngredients}/{used}/deactivate")).Status.Should().Be(200);

        (await PutAsync(other, Row(used, 10))).FieldError("ingredients[0].activeIngredientId").Should().Be("CATALOG.REFERENCE_DATA_INACTIVE");
        var updated = await pharmacy.Owner.PutAsync($"{Medicines}/{medicine.Id}", medicine.UpdateRequest(new { genericName = "x" }), medicine.ETag);
        updated["ingredients"].GetArrayLength().Should().Be(1);

        (await pharmacy.Owner.DeleteAsync($"{ActiveIngredients}/{used}")).Code.Should().Be("CATALOG.REFERENCE_DATA_IN_USE");
        (await pharmacy.Owner.DeleteAsync($"{ActiveIngredients}/{unused}")).Status.Should().Be(204);
    }

    [Fact] // US-03-05-AC2: rows with the same position keep the order of the request, so the composed text is recognised later
    public async Task Rows_with_the_same_position_do_not_freeze_the_strength_text()
    {
        var (first, second) = (await pharmacy.IngredientAsync($"Zinc {Guid.NewGuid():N}"), await pharmacy.IngredientAsync($"Aspirin {Guid.NewGuid():N}"));
        var composed = await PutAsync(await pharmacy.MedicineAsync(), Row(first, 500, sortOrder: 1), Row(second, 65, sortOrder: 1));
        composed["strengthText"].GetString().Should().Be("500 mg / 65 mg");

        (await PutAsync(composed, Row(second, 100)))["strengthText"].GetString().Should().Be("100 mg");
    }
}
