using System.Text.Json;
using FluentAssertions;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.Modules.Organization.Infrastructure.Settings;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

public sealed class SettingsTests(PostgreSqlFixture db) : IClassFixture<PostgreSqlFixture>
{
    private readonly Guid _org = Guid.CreateVersion7();
    private readonly Guid _branch = Guid.CreateVersion7();
    private readonly Guid _actor = Guid.CreateVersion7();

    private SettingsService Service => new(db.ConnectionString);

    private static JsonElement J<T>(T value) => JsonSerializer.SerializeToElement(value);

    [Fact] // FR-10-038: default -> organization -> branch
    public async Task Effective_value_falls_back_from_branch_to_organization_to_default()
    {
        var service = Service;

        var initial = (await service.GetAsync(_org, _branch, "NearExpiryThresholdDays")).Value!;
        initial.Source.Should().Be(SettingSource.Default);
        initial.Value.GetInt32().Should().Be(90);

        (await service.SetBranchAsync(_org, _branch, _actor, "NearExpiryThresholdDays", J(60))).IsSuccess.Should().BeTrue();
        var branch = (await service.GetAsync(_org, _branch, "NearExpiryThresholdDays")).Value!;
        branch.Source.Should().Be(SettingSource.Branch);
        branch.Value.GetInt32().Should().Be(60);

        (await service.RemoveBranchOverrideAsync(_org, _branch, _actor, "NearExpiryThresholdDays")).IsSuccess.Should().BeTrue();
        (await service.GetAsync(_org, _branch, "NearExpiryThresholdDays")).Value!.Source.Should().Be(SettingSource.Default);
    }

    [Fact]
    public async Task Organization_value_applies_to_every_branch_until_overridden()
    {
        var service = Service;
        (await service.SetOrganizationAsync(_org, _actor, "ReturnWindowDays", J(30))).IsSuccess.Should().BeTrue();

        var effective = (await service.GetAsync(_org, _branch, "ReturnWindowDays")).Value!;

        effective.Source.Should().Be(SettingSource.Organization);
        effective.Value.GetInt32().Should().Be(30);
    }

    [Fact]
    public async Task Unknown_key_is_rejected()
    {
        var result = await Service.SetOrganizationAsync(_org, _actor, "NoSuchSetting", J(1));

        result.Error!.Code.Should().Be("SETTINGS.UNKNOWN_KEY");
    }

    [Theory]
    [InlineData("ReturnWindowDays", "\"thirty\"")] // wrong type
    [InlineData("ReturnWindowDays", "400")] // above 365
    [InlineData("ReturnWindowDays", "-1")]
    [InlineData("DefaultLanguage", "\"fr\"")] // not in the enum
    [InlineData("EnforcePrescriptionForRxOnly", "\"yes\"")] // not a boolean
    public async Task Invalid_values_are_rejected_and_nothing_is_stored(string key, string json)
    {
        var service = Service;

        var result = await service.SetOrganizationAsync(_org, _actor, key, JsonDocument.Parse(json).RootElement.Clone());

        result.Error!.Code.Should().Be("SETTINGS.INVALID_VALUE");
        (await service.GetAsync(_org, null, key)).Value!.Source.Should().Be(SettingSource.Default);
    }

    [Fact] // a Branch-scope key cannot be written at organization level, and an Organization-scope key not per branch
    public async Task Scope_rules_are_enforced()
    {
        var service = Service;

        (await service.SetOrganizationAsync(_org, _actor, "TimeZone", J("Africa/Cairo"))).Error!.Code.Should().Be("SETTINGS.SCOPE_NOT_ALLOWED");
        (await service.SetBranchAsync(_org, _branch, _actor, "Currency", J("EGP"))).Error!.Code.Should().Be("SETTINGS.SCOPE_NOT_ALLOWED");
    }

    [Fact] // FR-10-039: audit entry with key, before and after
    public async Task Every_change_is_audited_with_before_and_after()
    {
        var service = Service;
        await service.SetOrganizationAsync(_org, _actor, "ReturnWindowDays", J(21));
        await service.SetOrganizationAsync(_org, _actor, "ReturnWindowDays", J(28));

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT action, before_json::text, after_json::text FROM platform.audit_logs WHERE organization_id = @o AND entity_type = 'Setting' ORDER BY occurred_at, id", connection);
        command.Parameters.AddWithValue("o", _org);
        var rows = new List<(string Action, string? Before, string After)>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                rows.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2)));
            }
        }

        rows.Should().HaveCount(2);
        rows.Should().OnlyContain(r => r.Action == "SETTINGS.ORGANIZATION_SETTING_CHANGED");
        rows[0].Before.Should().BeNull();
        rows[0].After.Should().Contain("21");
        rows[1].Before.Should().Contain("21");
        rows[1].After.Should().Contain("28");
    }

    [Fact] // FR-10-039: optimistic concurrency (412)
    public async Task A_stale_version_is_rejected_with_precondition_failed()
    {
        var service = Service;
        var first = (await service.SetOrganizationAsync(_org, _actor, "ReturnWindowDays", J(10))).Value!;
        await service.SetOrganizationAsync(_org, _actor, "ReturnWindowDays", J(11), expectedVersion: first.Version);

        var stale = await service.SetOrganizationAsync(_org, _actor, "ReturnWindowDays", J(12), expectedVersion: first.Version);

        stale.Error!.Kind.Should().Be(ErrorKind.PreconditionFailed);
        stale.Error.Code.Should().Be("COMMON.CONCURRENCY_CONFLICT");
        (await service.GetAsync(_org, null, "ReturnWindowDays")).Value!.Value.GetInt32().Should().Be(11);
    }

    [Fact]
    public async Task GetAll_returns_every_registered_setting_with_its_source()
    {
        var all = await Service.GetAllAsync(_org, _branch);

        all.Select(s => s.Key).Should().Contain(["Currency", "DefaultLanguage", "NearExpiryThresholdDays", "TimeZone", "PricesIncludeTax"]);
        all.Should().OnlyContain(s => s.Source == SettingSource.Default);
    }

    [Fact] // settings of one organization never leak into another (kept for when a second organization exists)
    public async Task Settings_are_stored_per_organization()
    {
        var service = Service;
        await service.SetOrganizationAsync(_org, _actor, "ReturnWindowDays", J(5));

        (await service.GetAsync(Guid.CreateVersion7(), null, "ReturnWindowDays")).Value!.Source.Should().Be(SettingSource.Default);
    }
}
