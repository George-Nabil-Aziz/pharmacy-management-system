using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Organization.Infrastructure.Settings;

public sealed record EffectiveSetting(string Key, JsonElement Value, SettingSource Source, int Version);

/// <summary>
/// Reads and writes settings (FR-10-037…039). Effective value = branch override, then organization value, then the
/// registry default. Every change is validated against the registry, audited in the same transaction and protected by
/// an optimistic version. Values are read from the database on every call, so a change takes effect immediately.
/// </summary>
public sealed class SettingsService(string connectionString) : ISettingsReader
{
    private const string OrganizationChanged = "SETTINGS.ORGANIZATION_SETTING_CHANGED";
    private const string BranchChanged = "SETTINGS.BRANCH_SETTING_CHANGED";
    private const string OrganizationTable = "org.organization_settings";
    private const string BranchTable = "org.branch_settings";

    public async Task<Result<EffectiveSetting>> GetAsync(Guid organizationId, Guid? branchId, string key, CancellationToken cancellationToken = default)
    {
        if (!SettingsRegistry.All.TryGetValue(key, out var definition))
        {
            return Result<EffectiveSetting>.Failure(Unknown(key));
        }

        await using var connection = await OpenAsync(cancellationToken);
        return Result<EffectiveSetting>.Success(await ResolveAsync(connection, organizationId, branchId, definition, cancellationToken));
    }

    public async Task<T> ReadAsync<T>(Guid organizationId, Guid? branchId, string key, CancellationToken cancellationToken)
    {
        var setting = await GetAsync(organizationId, branchId, key, cancellationToken);
        return setting.IsSuccess ? setting.Value!.Value.Deserialize<T>()! : throw new ArgumentException(setting.Error!.Message, nameof(key));
    }

    public async Task<IReadOnlyList<EffectiveSetting>> GetAllAsync(Guid organizationId, Guid? branchId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        var list = new List<EffectiveSetting>();
        foreach (var definition in SettingsRegistry.All.Values.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            list.Add(await ResolveAsync(connection, organizationId, branchId, definition, cancellationToken));
        }

        return list;
    }

    public Task<Result<EffectiveSetting>> SetOrganizationAsync(Guid organizationId, Guid actor, string key, JsonElement value, int? expectedVersion = null, CancellationToken cancellationToken = default)
        => SetAsync(organizationId, null, actor, key, value, expectedVersion, cancellationToken);

    public Task<Result<EffectiveSetting>> SetBranchAsync(Guid organizationId, Guid branchId, Guid actor, string key, JsonElement value, int? expectedVersion = null, CancellationToken cancellationToken = default)
        => SetAsync(organizationId, branchId, actor, key, value, expectedVersion, cancellationToken);

    public async Task<Result> RemoveBranchOverrideAsync(Guid organizationId, Guid branchId, Guid actor, string key, CancellationToken cancellationToken = default)
    {
        if (!SettingsRegistry.All.TryGetValue(key, out var definition))
        {
            return Result.Failure(Unknown(key));
        }

        if (definition.Scope != SettingScope.OrgWithBranchOverride)
        {
            return Result.Failure(ScopeNotAllowed(key));
        }

        await using var connection = await OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);
        var before = await ReadRowAsync(connection, tx, BranchTable, organizationId, branchId, key, forUpdate: true, cancellationToken);
        if (before is null)
        {
            return Result.Success();
        }

        await using (var delete = new NpgsqlCommand("DELETE FROM org.branch_settings WHERE organization_id = @o AND branch_id = @b AND key = @k", connection, tx))
        {
            delete.Parameters.AddWithValue("o", organizationId);
            delete.Parameters.AddWithValue("b", branchId);
            delete.Parameters.AddWithValue("k", key);
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }

        await AuditAsync(connection, tx, organizationId, branchId, actor, BranchChanged, key, before.Value.Json, null, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return Result.Success();
    }

    private async Task<Result<EffectiveSetting>> SetAsync(Guid organizationId, Guid? branchId, Guid actor, string key, JsonElement value, int? expectedVersion, CancellationToken cancellationToken)
    {
        if (!SettingsRegistry.All.TryGetValue(key, out var definition))
        {
            return Result<EffectiveSetting>.Failure(Unknown(key));
        }

        if (branchId is null ? !definition.AllowsOrganization : !definition.AllowsBranch)
        {
            return Result<EffectiveSetting>.Failure(ScopeNotAllowed(key));
        }

        var problem = definition.Validate(value);
        if (problem is not null)
        {
            return Result<EffectiveSetting>.Failure(new Error(
                "SETTINGS.INVALID_VALUE",
                $"{key} {problem}.",
                ErrorKind.Validation,
                new Dictionary<string, string[]> { [key] = ["SETTINGS.INVALID_VALUE"] }));
        }

        var table = branchId is null ? OrganizationTable : BranchTable;
        await using var connection = await OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);

        var before = await ReadRowAsync(connection, tx, table, organizationId, branchId, key, forUpdate: true, cancellationToken);
        if (expectedVersion is not null && (before?.Version ?? 0) != expectedVersion)
        {
            return Result<EffectiveSetting>.Failure(new Error("COMMON.CONCURRENCY_CONFLICT", "The setting was changed by someone else.", ErrorKind.PreconditionFailed));
        }

        var json = value.GetRawText();
        var sql = branchId is null
            ? """
              INSERT INTO org.organization_settings (organization_id, key, value, version, updated_by)
              VALUES (@o, @k, @v, 1, @u)
              ON CONFLICT (organization_id, key) DO UPDATE SET value = EXCLUDED.value,
                  version = org.organization_settings.version + 1, updated_by = EXCLUDED.updated_by, updated_at = now()
              RETURNING version
              """
            : """
              INSERT INTO org.branch_settings (organization_id, branch_id, key, value, version, updated_by)
              VALUES (@o, @b, @k, @v, 1, @u)
              ON CONFLICT (organization_id, branch_id, key) DO UPDATE SET value = EXCLUDED.value,
                  version = org.branch_settings.version + 1, updated_by = EXCLUDED.updated_by, updated_at = now()
              RETURNING version
              """;

        int version;
        await using (var upsert = new NpgsqlCommand(sql, connection, tx))
        {
            upsert.Parameters.AddWithValue("o", organizationId);
            if (branchId is not null)
            {
                upsert.Parameters.AddWithValue("b", branchId.Value);
            }

            upsert.Parameters.AddWithValue("k", key);
            upsert.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Jsonb) { Value = json });
            upsert.Parameters.AddWithValue("u", actor);
            version = (int)(await upsert.ExecuteScalarAsync(cancellationToken))!;
        }

        await AuditAsync(connection, tx, organizationId, branchId, actor, branchId is null ? OrganizationChanged : BranchChanged, key, before?.Json, json, cancellationToken);
        await tx.CommitAsync(cancellationToken);

        var source = branchId is null ? SettingSource.Organization : SettingSource.Branch;
        return Result<EffectiveSetting>.Success(new EffectiveSetting(key, value.Clone(), source, version));
    }

    private static Task AuditAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid organizationId, Guid? branchId, Guid actor, string action, string key, string? beforeJson, string? afterJson, CancellationToken cancellationToken)
    {
        var entry = new AuditEntry(
            organizationId,
            branchId,
            actor,
            action,
            "Setting",
            Guid.CreateVersion7(),
            Wrap(key, beforeJson),
            Wrap(key, afterJson),
            Guid.NewGuid().ToString("N"));
        return AuditWriter.WriteAsync(connection, tx, entry, cancellationToken);
    }

    private static string? Wrap(string key, string? valueJson)
    {
        if (valueJson is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(valueJson);
        return JsonSerializer.Serialize(new { key, value = document.RootElement });
    }

    private static async Task<EffectiveSetting> ResolveAsync(NpgsqlConnection connection, Guid organizationId, Guid? branchId, SettingDefinition definition, CancellationToken cancellationToken)
    {
        if (branchId is not null && definition.AllowsBranch)
        {
            var branchRow = await ReadRowAsync(connection, null, BranchTable, organizationId, branchId, definition.Key, forUpdate: false, cancellationToken);
            if (branchRow is not null)
            {
                return new EffectiveSetting(definition.Key, Parse(branchRow.Value.Json), SettingSource.Branch, branchRow.Value.Version);
            }
        }

        if (definition.AllowsOrganization)
        {
            var organizationRow = await ReadRowAsync(connection, null, OrganizationTable, organizationId, null, definition.Key, forUpdate: false, cancellationToken);
            if (organizationRow is not null)
            {
                return new EffectiveSetting(definition.Key, Parse(organizationRow.Value.Json), SettingSource.Organization, organizationRow.Value.Version);
            }
        }

        return new EffectiveSetting(definition.Key, definition.Default, SettingSource.Default, 0);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static async Task<(string Json, int Version)?> ReadRowAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string table, Guid organizationId, Guid? branchId, string key, bool forUpdate, CancellationToken cancellationToken)
    {
        var where = branchId is null ? "organization_id = @o AND key = @k" : "organization_id = @o AND branch_id = @b AND key = @k";
        var sql = $"SELECT value::text, version FROM {table} WHERE {where}{(forUpdate ? " FOR UPDATE" : string.Empty)}";
#pragma warning disable CA2100 // Table names and clauses are constants of this class; values are parameters.
        await using var command = new NpgsqlCommand(sql, connection, tx);
#pragma warning restore CA2100
        command.Parameters.AddWithValue("o", organizationId);
        if (branchId is not null)
        {
            command.Parameters.AddWithValue("b", branchId.Value);
        }

        command.Parameters.AddWithValue("k", key);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetString(0), reader.GetInt32(1)) : null;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static Error Unknown(string key) => new("SETTINGS.UNKNOWN_KEY", $"Unknown setting '{key}'.", ErrorKind.Validation);

    private static Error ScopeNotAllowed(string key) => new("SETTINGS.SCOPE_NOT_ALLOWED", $"Setting '{key}' cannot be changed at this level.", ErrorKind.Validation);
}
