using FluentAssertions;
using Npgsql;
using Pharmacy.Host.Bootstrap;
using Pharmacy.Modules.Identity.Infrastructure;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

public sealed class ProvisioningTests(PostgreSqlFixture db) : IClassFixture<PostgreSqlFixture>
{
    private OrganizationProvisioner Provisioner => new(db.ConnectionString, TimeProvider.System);

    private static ProvisioningDefinition Definition(string? ownerEmail = null, string branchCode = "CAI01", string timeZone = "Africa/Cairo") => new(
        new OrganizationDefinition("صيدلية النور", "Al-Nour Pharmacy LLC"),
        new BranchDefinition(branchCode, "الفرع الرئيسي", timeZone),
        new OwnerDefinition(ownerEmail ?? $"owner{Guid.NewGuid():N}@example.eg", "George Nabil", "Nile-Pharma-2026"));

    private async Task<long> CountAsync(string table)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {table}", connection);
#pragma warning restore CA2100
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Fact] // US-02-04-AC1/AC8: organization, branch and owner created together; owner must change the temporary password
    public async Task Provisioning_creates_the_pharmacy_branch_and_owner()
    {
        var definition = Definition();

        var result = await Provisioner.ProvisionAsync(definition, allowAdditionalOrganization: true);

        result.IsSuccess.Should().BeTrue();
        var created = result.Value!;
        var login = await new AuthService(db.ConnectionString, new TokenService(System.Security.Cryptography.ECDsa.Create(), "pharmacy", TimeProvider.System), MfaKey.CreateRandom(), TimeProvider.System)
            .LoginAsync(definition.Owner.Email, definition.Owner.TemporaryPassword, null, null);
        login.IsSuccess.Should().BeTrue();
        login.Value!.Session!.OrganizationId.Should().Be(created.OrganizationId);

        var profile = await new UserStore(db.ConnectionString, TimeProvider.System).GetProfileAsync(created.OwnerUserId);
        profile!.MustChangePassword.Should().BeTrue();
    }

    [Fact] // US-02-04-AC8: a second organization is refused unless explicitly allowed (single-pharmacy scope, ADR-011)
    public async Task A_second_organization_is_refused_by_default_and_nothing_is_created()
    {
        await Provisioner.ProvisionAsync(Definition(), allowAdditionalOrganization: true);
        var organizations = await CountAsync("org.organizations");
        var users = await CountAsync("identity.users");

        var second = await Provisioner.ProvisionAsync(Definition(), allowAdditionalOrganization: false);

        second.Error!.Code.Should().Be("ORG.ALREADY_PROVISIONED");
        (await CountAsync("org.organizations")).Should().Be(organizations);
        (await CountAsync("identity.users")).Should().Be(users);
    }

    [Fact] // US-02-04-AC6
    public async Task Invalid_branch_code_and_time_zone_are_both_reported()
    {
        var result = await Provisioner.ProvisionAsync(Definition(branchCode: "ca1", timeZone: "Cairo"), allowAdditionalOrganization: true);

        result.Error!.Code.Should().Be("COMMON.VALIDATION_FAILED");
        result.Error.FieldErrors!.Values.SelectMany(v => v).Should().Contain(["ORG.BRANCH_CODE_INVALID", "ORG.TIME_ZONE_INVALID"]);
    }

    [Fact] // US-02-04-AC5: owner e-mail already used, nothing created (atomic)
    public async Task An_owner_email_in_use_is_refused_and_nothing_is_created()
    {
        var email = $"taken{Guid.NewGuid():N}@example.eg";
        await Provisioner.ProvisionAsync(Definition(email), allowAdditionalOrganization: true);
        var organizations = await CountAsync("org.organizations");
        var branches = await CountAsync("org.branches");

        var result = await Provisioner.ProvisionAsync(Definition(email.ToUpperInvariant()), allowAdditionalOrganization: true);

        result.Error!.Code.Should().Be("ORG.OWNER_EMAIL_IN_USE");
        (await CountAsync("org.organizations")).Should().Be(organizations);
        (await CountAsync("org.branches")).Should().Be(branches);
    }

    [Theory] // US-02-04-AC3: the failure comes after the organization and the branch were written
    [InlineData("identity.users")]
    [InlineData("identity.user_roles")]
    [InlineData("catalog.tax_categories")]
    [InlineData("platform.audit_logs")]
    public async Task A_failure_in_the_middle_leaves_nothing(string table)
    {
        string[] tables = ["org.organizations", "org.branches", "identity.users", "identity.roles", "identity.user_roles", "catalog.dosage_forms", "catalog.tax_categories", "platform.audit_logs"];
        var before = new List<long>();
        foreach (var t in tables) before.Add(await CountAsync(t));
        await ExecuteAsync($"CREATE FUNCTION public.fail() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'injected fault'; END; $$; CREATE TRIGGER fail AFTER INSERT ON {table} FOR EACH ROW EXECUTE FUNCTION public.fail()");
        try
        {
            await FluentActions.Awaiting(() => Provisioner.ProvisionAsync(Definition(), allowAdditionalOrganization: true)).Should().ThrowAsync<Exception>();
        }
        finally
        {
            await ExecuteAsync("DROP FUNCTION public.fail() CASCADE");
        }

        var after = new List<long>();
        foreach (var t in tables) after.Add(await CountAsync(t));
        after.Should().Equal(before);
        (await Provisioner.ProvisionAsync(Definition(), allowAdditionalOrganization: true)).IsSuccess.Should().BeTrue("the next attempt works");
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
#pragma warning disable CA2100
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A_weak_temporary_password_is_refused()
    {
        var definition = Definition() with { Owner = new OwnerDefinition($"o{Guid.NewGuid():N}@example.eg", "Owner", "password123") };

        var result = await Provisioner.ProvisionAsync(definition, allowAdditionalOrganization: true);

        result.Error!.FieldErrors!.Values.SelectMany(v => v).Should().Contain("IDENTITY.PASSWORD_BLOCKLISTED");
    }

    [Fact]
    public async Task Provisioning_is_audited()
    {
        var created = (await Provisioner.ProvisionAsync(Definition(), allowAdditionalOrganization: true)).Value!;

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM platform.audit_logs WHERE organization_id = @o AND action = 'ORG.ORGANIZATION_PROVISIONED'", connection);
        command.Parameters.AddWithValue("o", created.OrganizationId);
        ((long)(await command.ExecuteScalarAsync())!).Should().Be(1);
    }
}
