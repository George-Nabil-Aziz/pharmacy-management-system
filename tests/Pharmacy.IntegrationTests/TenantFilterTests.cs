using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Organization.Infrastructure;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

public sealed class TenantFilterTests(PostgreSqlFixture db) : IClassFixture<PostgreSqlFixture>
{
    private static readonly Guid OrgA = Guid.CreateVersion7();
    private static readonly Guid OrgB = Guid.CreateVersion7();

    private OrganizationDbContext ContextFor(Guid organization)
        => new(new DbContextOptionsBuilder<OrganizationDbContext>().UseNpgsql(db.ConnectionString).Options, new FixedTenantContext(organization));

    private async Task SeedBranchAsync(Guid organization, string code)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO org.branches (id, organization_id, code, name) VALUES (@id, @org, @code, @code)", connection);
        command.Parameters.AddWithValue("id", Guid.CreateVersion7());
        command.Parameters.AddWithValue("org", organization);
        command.Parameters.AddWithValue("code", code);
        await command.ExecuteNonQueryAsync();
    }

    [Fact] // US-02-01: the global filter limits every query to the current organization
    public async Task Queries_return_only_rows_of_the_current_organization()
    {
        await SeedBranchAsync(OrgA, "A1");
        await SeedBranchAsync(OrgB, "B1");

        await using var asA = ContextFor(OrgA);
        await using var asB = ContextFor(OrgB); // same DbContext type, different tenant: the filter must be per instance

        (await asA.Branches.Select(b => b.Code).ToListAsync()).Should().Contain("A1").And.NotContain("B1");
        (await asB.Branches.Select(b => b.Code).ToListAsync()).Should().Contain("B1").And.NotContain("A1");
    }

    [Fact] // AT-10: every tenant-owned entity must have the global filter
    public void Every_tenant_owned_entity_has_a_query_filter()
    {
        using var context = ContextFor(OrgA);

        var unfiltered = context.Model.GetEntityTypes()
            .Where(t => typeof(ITenantOwned).IsAssignableFrom(t.ClrType) && t.GetDeclaredQueryFilters().Count == 0)
            .Select(t => t.ClrType.Name)
            .ToList();

        unfiltered.Should().BeEmpty();
    }

    [Fact]
    public void Fixed_tenant_context_rejects_an_empty_organization_id()
    {
        var act = () => new FixedTenantContext(Guid.Empty);

        act.Should().Throw<ArgumentException>();
    }
}
