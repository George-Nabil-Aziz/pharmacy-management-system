using FluentAssertions;

namespace Pharmacy.IntegrationTests;

/// <summary>Category tree (US-03-02).</summary>
public sealed class CatalogCategoryTests(TestPharmacy pharmacy) : IClassFixture<TestPharmacy>
{
    private const string Url = "/api/v1/catalog/categories";

    private async Task<ApiResponse> CreateAsync(string name, Guid? parent = null)
    {
        var response = await pharmacy.Owner.PostAsync(Url, new { nameEn = name, parentId = parent });
        response.Status.Should().Be(201);
        return response;
    }

    [Fact] // US-03-02-AC1, AC2, AC4, TS-03-008, TS-03-009, TS-03-011
    public async Task Categories_have_three_levels_and_unique_sibling_names()
    {
        var pain = await CreateAsync("Pain relief");
        var analgesics = await CreateAsync("Analgesics", pain.Id);
        var combinations = await CreateAsync("Combinations", analgesics.Id);
        new[] { pain, analgesics, combinations }.Select(c => c["level"].GetInt32()).Should().Equal(1, 2, 3);

        var tree = (await pharmacy.Owner.GetAsync(Url + "/tree")).Body.EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == pain.Id);
        tree.GetProperty("children")[0].GetProperty("children")[0].GetProperty("nameEn").GetString().Should().Be("Combinations");

        var fourth = await pharmacy.Owner.PostAsync(Url, new { nameEn = "Too deep", parentId = combinations.Id });
        fourth.Status.Should().Be(422);
        fourth.Code.Should().Be("CATALOG.CATEGORY_DEPTH_EXCEEDED");

        (await pharmacy.Owner.PostAsync(Url, new { nameEn = "ANALGESICS", parentId = pain.Id })).Code.Should().Be("CATALOG.NAME_DUPLICATE");
        (await pharmacy.Owner.PostAsync(Url, new { nameEn = "pain  relief" })).Code.Should().Be("CATALOG.NAME_DUPLICATE", "root categories are siblings too");
        await CreateAsync("Analgesics", (await CreateAsync("Cold & Flu")).Id);
    }

    [Fact] // US-03-02-AC3, TS-03-010
    public async Task A_move_updates_the_levels_of_the_subtree_and_refuses_cycles_and_excess_depth()
    {
        var a = await CreateAsync("Move A");
        var b = await CreateAsync("Move B", a.Id);
        var c = await CreateAsync("Move C");
        var d = await CreateAsync("Move D", c.Id);

        Task<ApiResponse> MoveAsync(ApiResponse item, Guid? parent, string? etag = null)
            => pharmacy.Owner.PutAsync($"{Url}/{item.Id}", new { nameEn = item["nameEn"].GetString(), parentId = parent }, etag ?? item.ETag);

        (await MoveAsync(a, b.Id)).Code.Should().Be("CATALOG.CATEGORY_CYCLE");
        (await MoveAsync(c, b.Id)).Code.Should().Be("CATALOG.CATEGORY_DEPTH_EXCEEDED");

        var moved = await MoveAsync(c, a.Id);
        moved["level"].GetInt32().Should().Be(2);
        (await pharmacy.Owner.GetAsync($"{Url}/{d.Id}"))["level"].GetInt32().Should().Be(3);
        (await MoveAsync(c, null)).Status.Should().Be(412, "the first move changed the ETag");
        (await MoveAsync(b, Guid.NewGuid()))["errors"].GetProperty("parentId")[0].GetString().Should().Be("CATALOG.REFERENCE_DATA_NOT_FOUND");
    }

    [Fact] // BR-03-013: two moves that are valid alone but form a cycle together
    public async Task Simultaneous_moves_cannot_create_a_cycle()
    {
        var x = await CreateAsync("Race X");
        var y = await CreateAsync("Race Y");

        var results = await Task.WhenAll(
            pharmacy.Owner.PutAsync($"{Url}/{x.Id}", new { nameEn = "Race X", parentId = y.Id }, x.ETag),
            pharmacy.Owner.PutAsync($"{Url}/{y.Id}", new { nameEn = "Race Y", parentId = x.Id }, y.ETag));

        results.Select(r => r.Status).Should().BeEquivalentTo([200, 422]);
    }

    [Fact] // US-03-02-AC5, TS-03-012
    public async Task A_category_with_active_children_cannot_be_deactivated_or_deleted()
    {
        var parent = await CreateAsync("Parent");
        var child = await CreateAsync("Child", parent.Id);

        (await pharmacy.Owner.PostAsync($"{Url}/{parent.Id}/deactivate")).Code.Should().Be("CATALOG.CATEGORY_HAS_ACTIVE_CHILDREN");
        (await pharmacy.Owner.DeleteAsync($"{Url}/{parent.Id}")).Code.Should().Be("CATALOG.REFERENCE_DATA_IN_USE");

        (await pharmacy.Owner.PostAsync($"{Url}/{child.Id}/deactivate")).Status.Should().Be(200);
        (await pharmacy.Owner.PostAsync($"{Url}/{parent.Id}/deactivate")).Status.Should().Be(200);
        (await pharmacy.Owner.PostAsync($"{Url}/{child.Id}/reactivate")).Code.Should().Be("CATALOG.REFERENCE_DATA_INACTIVE", "its parent is inactive");
        (await pharmacy.Owner.PostAsync($"{Url}/{parent.Id}/reactivate"))["isActive"].GetBoolean().Should().BeTrue();
        (await pharmacy.Owner.GetAsync($"{Url}/{child.Id}"))["isActive"].GetBoolean().Should().BeFalse();

        (await pharmacy.Owner.DeleteAsync($"{Url}/{child.Id}")).Status.Should().Be(204);
        (await pharmacy.Owner.GetAsync($"{Url}/{child.Id}")).Code.Should().Be("CATALOG.REFERENCE_DATA_NOT_FOUND");
    }
}
