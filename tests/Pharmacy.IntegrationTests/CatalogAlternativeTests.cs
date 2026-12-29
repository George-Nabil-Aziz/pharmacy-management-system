using System.Text.Json;
using FluentAssertions;
using Pharmacy.Modules.Identity.Domain;
using static Pharmacy.IntegrationTests.CatalogData;

namespace Pharmacy.IntegrationTests;

/// <summary>Alternatives of a medicine and suggestions (US-03-13), also at the POS (US-06-01-AC5).</summary>
public sealed class CatalogAlternativeTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private static string Url(Guid medicine) => $"{Medicines}/{medicine}/alternatives";

    private Task<ApiResponse> LinkAsync(Guid medicine, Guid other, bool? bidirectional = null, string? note = null)
        => pharmacy.Owner.PostAsync(Url(medicine), new { alternativeMedicineId = other, bidirectional, note });

    private async Task<Guid> NewAsync(string? name = null) => (await pharmacy.MedicineAsync(name is null ? null : new { tradeNameEn = name })).Id;

    private async Task<Guid[]> LinkedAsync(Guid medicine) => [.. Items(await pharmacy.Owner.GetAsync(Url(medicine))).Select(a => a.GetProperty("medicine").GetProperty("id").GetGuid())];

    private static List<JsonElement> Items(ApiResponse answer)
    {
        answer.Status.Should().BeInRange(200, 299, answer.Text);
        return [.. answer["items"].EnumerateArray()];
    }

    private async Task ComposeAsync(Guid medicine, params (Guid Ingredient, decimal Strength, string Unit)[] rows)
    {
        var url = $"{Medicines}/{medicine}";
        (await pharmacy.Owner.PutAsync($"{url}/ingredients", rows.Select((r, i) => new { activeIngredientId = r.Ingredient, strengthValue = r.Strength, strengthUnit = r.Unit, sortOrder = i + 1 }).ToArray(), (await pharmacy.Owner.GetAsync(url)).ETag)).Status.Should().Be(200);
    }

    [Fact] // US-03-13-AC1, TS-03-074, FR-03-032
    public async Task Alternatives_are_linked_and_unlinked_both_ways()
    {
        var pharmacist = await pharmacy.UserAsync(SystemRoles.Pharmacist);
        var (one, two, three) = (await NewAsync(), await NewAsync("Alternative B"), await NewAsync("Alternative A"));

        var linked = await pharmacist.PostAsync(Url(one), new { alternativeMedicineId = two, note = " Same company " });

        linked.Status.Should().Be(201, linked.Text);
        var item = Items(linked).Should().ContainSingle().Subject;
        (item.GetProperty("medicine").GetProperty("id").GetGuid(), item.Text("note"), item.GetProperty("isMutual").GetBoolean()).Should().Be((two, "Same company", true));
        linked["disclaimer"].GetString().Should().Contain("No claim of therapeutic equivalence");
        (await LinkedAsync(two)).Should().Equal(one);
        (await LinkAsync(one, three, bidirectional: false)).Status.Should().Be(201);
        (await LinkedAsync(one)).Should().Equal([three, two], "ordered by name");
        (await LinkedAsync(three)).Should().BeEmpty();
        (await pharmacy.Owner.GetAsync($"{Medicines}/{one}"))["alternativesCount"].GetInt32().Should().Be(2);

        (await pharmacist.DeleteAsync($"{Url(one)}/{two}?bidirectional=false")).Status.Should().Be(204);
        (await LinkedAsync(one)).Should().Equal(three);
        (await LinkedAsync(two)).Should().Equal(one);
        (await pharmacist.DeleteAsync($"{Url(one)}/{two}")).Code.Should().Be("CATALOG.MEDICINE_NOT_FOUND", "it is not linked any more");
        (await LinkAsync(one, two)).Status.Should().Be(201, "the missing direction is added and the other one stays single");
        (await pharmacist.DeleteAsync($"{Url(one)}/{two}")).Status.Should().Be(204);
        (await LinkedAsync(two)).Should().BeEmpty();
        (await pharmacy.AuditCountAsync("CATALOG.ALTERNATIVE_LINKED", one)).Should().Be(3);
        (await pharmacy.AuditCountAsync("CATALOG.ALTERNATIVE_UNLINKED", one)).Should().Be(2);
    }

    [Fact] // US-03-13-AC2, TS-03-075, VR-03-025
    public async Task Wrong_links_are_refused_and_leave_nothing()
    {
        var (one, two, inactive) = (await NewAsync(), await NewAsync(), await NewAsync());
        (await pharmacy.Owner.PostAsync($"{Medicines}/{inactive}/deactivate", new { reason = "No longer made" })).Status.Should().Be(200);
        async Task RefusedAsync(Guid from, Guid to, int status, string code)
        {
            var refused = await LinkAsync(from, to);
            (refused.Status, refused.Code).Should().Be((status, code));
        }

        await RefusedAsync(one, one, 422, "CATALOG.ALTERNATIVE_SELF_REFERENCE");
        await RefusedAsync(one, inactive, 422, "CATALOG.MEDICINE_INACTIVE");
        await RefusedAsync(one, Guid.NewGuid(), 404, "CATALOG.MEDICINE_NOT_FOUND");
        (await pharmacy.Owner.PostAsync(Url(one), new { note = new string('n', 201) })).FieldError("alternativeMedicineId").Should().Be("COMMON.REQUIRED");

        var parallel = await Task.WhenAll(LinkAsync(one, two), LinkAsync(two, one), LinkAsync(one, two));
        parallel.Select(r => r.Status).Should().BeEquivalentTo([201, 409, 409]);
        parallel.Where(r => r.Status == 409).Should().OnlyContain(r => r.Code == "CATALOG.ALTERNATIVE_DUPLICATE");

        // 19 links are there; of several at the same time only one is the twentieth. The reverse direction has the same limit.
        await pharmacy.ExecuteAsync("""
            WITH copies AS (INSERT INTO catalog.medicines (id, organization_id, code, trade_name_en, normalized_name_en, category_id, dosage_form_id, tax_category_id, pack_size, base_unit_name_en)
                SELECT gen_random_uuid(), organization_id, 'LIM-' || n, 'Limit ' || n, 'limit ' || n, category_id, dosage_form_id, tax_category_id, 1, 'tablet' FROM catalog.medicines, generate_series(1, 18) n WHERE id = @m RETURNING id, organization_id)
            INSERT INTO catalog.medicine_alternatives (organization_id, medicine_id, alternative_medicine_id, created_at, created_by) SELECT organization_id, @m, id, now(), @u FROM copies
            """, ("m", one), ("u", pharmacy.OwnerId));
        var more = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => NewAsync()));
        var last = await Task.WhenAll(more.Select(m => LinkAsync(one, m)));
        last.Select(r => r.Status).Should().BeEquivalentTo([201, 422, 422, 422]);
        last.Where(r => r.Status == 422).Should().OnlyContain(r => r.Code == "CATALOG.ALTERNATIVE_LIMIT_EXCEEDED");
        var refusedOne = more[Array.FindIndex(last, r => r.Status == 422)];
        await RefusedAsync(refusedOne, one, 422, "CATALOG.ALTERNATIVE_LIMIT_EXCEEDED");
        (await LinkedAsync(refusedOne)).Should().BeEmpty("no partial link");
        (await pharmacy.Owner.PostAsync(Url(refusedOne), new { alternativeMedicineId = one, bidirectional = false })).Status.Should().Be(201);
    }

    [Fact] // US-03-13-AC3, TS-03-076, FR-03-033
    public async Task Suggestions_have_exactly_the_same_composition()
    {
        var (a, b, syrup) = (await pharmacy.IngredientAsync(), await pharmacy.IngredientAsync(), await pharmacy.DosageFormAsync("SYRUP"));
        async Task<Guid> With(string name, Guid? form, params (Guid, decimal, string)[] rows)
        {
            var medicine = (await pharmacy.MedicineAsync(new { tradeNameEn = Unique(name), dosageFormId = form })).Id;
            if (rows.Length > 0) await ComposeAsync(medicine, rows);
            return medicine;
        }

        var source = await With("Source", null, (a, 500, "mg"), (b, 65, "mg"));
        var same = await With("Same", null, (b, 65, "mg"), (a, 500, "mg"));
        var linked = await With("Linked", null, (a, 500, "mg"), (b, 65, "mg"));
        var inactive = await With("Inactive", null, (a, 500, "mg"), (b, 65, "mg"));
        await With("Other form", syrup, (a, 500, "mg"), (b, 65, "mg"));
        await With("Stronger", null, (a, 1000, "mg"), (b, 65, "mg"));
        await With("Other unit", null, (a, 500, "mcg"), (b, 65, "mg"));
        await With("Only one", null, (a, 500, "mg"));
        await With("One more", null, (a, 500, "mg"), (b, 65, "mg"), (await pharmacy.IngredientAsync(), 1, "mg"));
        var unknown = await With("Unknown", null);
        await With("Unknown too", null);
        await LinkAsync(source, linked);
        await pharmacy.Owner.PostAsync($"{Medicines}/{inactive}/deactivate", new { reason = "No longer made" });
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        var suggested = await cashier.GetAsync($"{Medicines}/{source}/alternative-suggestions");

        Items(suggested).Select(m => m.GetProperty("id").GetGuid()).Should().Equal(same);
        suggested["disclaimer"].GetString().Should().Contain("pharmacist");
        Items(await cashier.GetAsync($"{Medicines}/{unknown}/alternative-suggestions")).Should().BeEmpty("nothing is known about its composition");

        await pharmacy.ExecuteAsync("""
            WITH copies AS (INSERT INTO catalog.medicines (id, organization_id, code, trade_name_en, normalized_name_en, category_id, dosage_form_id, tax_category_id, pack_size, base_unit_name_en)
                SELECT gen_random_uuid(), organization_id, 'SUG-' || n, 'Suggested ' || n, 'suggested ' || n, category_id, dosage_form_id, tax_category_id, 1, 'tablet' FROM catalog.medicines, generate_series(1, 25) n WHERE id = @m RETURNING id, organization_id),
            prices AS (INSERT INTO catalog.medicine_prices (organization_id, medicine_id, pack_price) SELECT organization_id, id, 1 FROM copies)
            INSERT INTO catalog.medicine_ingredients SELECT c.organization_id, c.id, i.active_ingredient_id, i.strength_value, i.strength_unit, i.sort_order FROM copies c, catalog.medicine_ingredients i WHERE i.medicine_id = @m
            """, ("m", source));
        Items(await cashier.GetAsync($"{Medicines}/{source}/alternative-suggestions")).Should().HaveCount(20);
    }

    [Fact] // US-03-13-AC4, TS-03-077 (the other pharmacy: OtherOrganizationTests)
    public async Task Linking_needs_the_permission()
    {
        var (one, two, cashier) = (await NewAsync(), await NewAsync(), await pharmacy.UserAsync(SystemRoles.Cashier));
        var denied = await cashier.PostAsync(Url(one), new { alternativeMedicineId = two });
        (denied.Status, denied.Code).Should().Be((403, "IDENTITY.PERMISSION_DENIED"));
        (await cashier.DeleteAsync($"{Url(one)}/{two}")).Status.Should().Be(403);
        (await cashier.GetAsync(Url(one))).Status.Should().Be(200);
        (await cashier.GetAsync($"{Url(one)}?branchId={pharmacy.OtherBranchId}")).Code.Should().Be("IDENTITY.BRANCH_ACCESS_DENIED");
        (await cashier.GetAsync($"{Medicines}/{Guid.NewGuid()}/alternative-suggestions")).Code.Should().Be("CATALOG.MEDICINE_NOT_FOUND");
    }

    [Fact] // SPEC-03 edge cases: deactivated and deleted medicines
    public async Task Links_of_an_inactive_medicine_stay_and_those_of_a_deleted_one_go()
    {
        var (one, two, three) = (await NewAsync(), await NewAsync(), await NewAsync());
        await LinkAsync(one, two);
        await LinkAsync(one, three);
        await pharmacy.Owner.PostAsync($"{Medicines}/{two}/deactivate", new { reason = "No longer made" });
        (await pharmacy.Owner.DeleteAsync($"{Medicines}/{three}")).Status.Should().Be(204);
        Items(await pharmacy.Owner.GetAsync(Url(one))).Should().ContainSingle().Which.GetProperty("medicine").Text("status").Should().Be("Inactive");
        (await pharmacy.Owner.DeleteAsync($"{Url(one)}/{two}")).Status.Should().Be(204, "an inactive medicine can be unlinked");
    }

    [Fact] // US-06-01-AC5, TS-06-005, FR-06-003
    public async Task The_pos_lists_only_alternatives_that_can_be_sold_now()
    {
        var (empty, inStock, alsoEmpty, inactive) = (await pharmacy.InStockAsync(0), await pharmacy.InStockAsync(30), await pharmacy.InStockAsync(0), await pharmacy.InStockAsync(30));
        foreach (var other in new[] { inStock, alsoEmpty, inactive }) (await LinkAsync(empty, other)).Status.Should().Be(201);
        await pharmacy.Owner.PostAsync($"{Medicines}/{inactive}/deactivate", new { reason = "No longer made", acknowledgeStock = true });
        var pos = $"/api/v1/branches/{pharmacy.BranchId}/pos/medicines";
        var cashier = await pharmacy.UserAsync(SystemRoles.Cashier);

        var found = await cashier.GetAsync($"{pos}/{empty}/alternatives");

        var only = Items(found).Should().ContainSingle().Subject;
        (only.GetProperty("id").GetGuid(), only.GetProperty("packPrice").GetDecimal(), only.GetProperty("sellableQuantity").GetInt32()).Should().Be((inStock, 10m, 30));
        found["disclaimer"].GetString().Should().Contain("No claim");
        (await cashier.GetAsync($"{pos}/{Guid.NewGuid()}/alternatives")).Code.Should().Be("CATALOG.MEDICINE_NOT_FOUND");
        (await (await pharmacy.UserAsync(SystemRoles.Inventory)).GetAsync($"{pos}/{empty}/alternatives")).Status.Should().Be(403);
    }
}
