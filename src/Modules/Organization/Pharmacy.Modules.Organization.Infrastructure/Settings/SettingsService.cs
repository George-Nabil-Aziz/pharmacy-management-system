using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Organization.Infrastructure.Settings;

/// <param name="InheritedValue">The value that applies when this one is removed.</param>
/// <param name="Overridable">False when the setting can only be changed for the whole organization.</param>
public sealed record EffectiveSetting(string Key, JsonElement Value, string Source, JsonElement InheritedValue, bool Overridable);

/// <summary>All settings of the organization (BranchId null) or of one branch. One ETag protects them together.</summary>
public sealed record SettingsView(Guid? BranchId, string ETag, IReadOnlyList<EffectiveSetting> Items);

/// <summary>
/// Reads and writes settings (FR-10-037…042). Effective value = branch value, then organization value, then the registry
/// default. Every change is validated against the registry and audited in the same transaction. Values are read from the
/// database on every call, so a change takes effect immediately.
/// </summary>
public sealed class SettingsService(Db db, IEnumerable<ITaxCategoryCheck> taxCategories) : ISettingsReader
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Row(string Key, JsonElement Value, string Version);

    public async Task<T> GetAsync<T>(Setting<T> setting, Guid organizationId, Guid? branchId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(setting);
        await using var s = await db.OpenAsync(cancellationToken);
        var stored = await s.ScalarAsync<string>("""
            SELECT COALESCE((SELECT value FROM org.branch_settings WHERE organization_id = @o AND branch_id = @b AND key = @k),
                            (SELECT value FROM org.organization_settings WHERE organization_id = @o AND key = @k))::text
            """, ("o", organizationId), ("b", branchId), ("k", setting.Key));
        return stored is null ? SettingsRegistry.All[setting.Key].Default.Deserialize<T>(Json)! : JsonSerializer.Deserialize<T>(stored, Json)!;
    }

    public async Task<SettingsView> ViewAsync(Guid organizationId, Guid? branchId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        return await ViewAsync(s, organizationId, branchId);
    }

    /// <summary>Sets the given values for the organization, or for one branch when <paramref name="branchId"/> is given. Other settings stay as they are.</summary>
    public async Task<Result<SettingsView>> UpdateAsync(Actor actor, Guid? branchId, IReadOnlyDictionary<string, JsonElement>? values, string ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (values is null || values.Count == 0)
        {
            return Result<SettingsView>.Failure(Errors.Validation(("values", "COMMON.REQUIRED")));
        }

        var errors = values.Select(v => (v.Key, Code: Check(v.Key, v.Value, branchId))).Where(e => e.Code is not null).Select(e => (e.Key, e.Code!)).ToArray();
        if (errors.Length > 0)
        {
            return Result<SettingsView>.Failure(Errors.Validation(errors));
        }

        return await db.TransactAsync(async s =>
        {
            await LockAsync(s, actor.OrganizationId);
            var before = await ViewAsync(s, actor.OrganizationId, branchId);
            if (before.ETag != ifMatch)
            {
                return Result<SettingsView>.Failure(Errors.Concurrency);
            }

            if (values.TryGetValue(SettingsRegistry.DefaultTaxCategory, out var category) && category.ValueKind != JsonValueKind.Null
                && !await IsActiveTaxCategoryAsync(s, actor.OrganizationId, category.GetGuid()))
            {
                return Result<SettingsView>.Failure(Errors.Validation((SettingsRegistry.DefaultTaxCategory, "COMMON.REFERENCE_NOT_FOUND")));
            }

            foreach (var (key, value) in values)
            {
                await s.ExecuteAsync(branchId is null
                    ? """
                      INSERT INTO org.organization_settings (organization_id, key, value, updated_by) VALUES (@o, @k, @v::jsonb, @u)
                      ON CONFLICT (organization_id, key) DO UPDATE SET value = EXCLUDED.value, updated_by = EXCLUDED.updated_by, updated_at = now()
                      """
                    : """
                      INSERT INTO org.branch_settings (organization_id, branch_id, key, value, updated_by) VALUES (@o, @b, @k, @v::jsonb, @u)
                      ON CONFLICT (organization_id, branch_id, key) DO UPDATE SET value = EXCLUDED.value, updated_by = EXCLUDED.updated_by, updated_at = now()
                      """, ("o", actor.OrganizationId), ("b", branchId), ("k", key), ("v", value.GetRawText()), ("u", actor.UserId));
                await AuditAsync(s, actor, branchId, key, before.Items.Single(i => i.Key == key).Value, value);
            }

            return await HasWindowConflictAsync(s, actor.OrganizationId)
                ? Result<SettingsView>.Failure(WindowConflict)
                : Result<SettingsView>.Success(await ViewAsync(s, actor.OrganizationId, branchId));
        }, cancellationToken);
    }

    /// <summary>Removes a branch value, so the branch inherits again. Succeeds when there is nothing to remove.</summary>
    public async Task<Result> RemoveOverrideAsync(Actor actor, Guid branchId, string key, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!SettingsRegistry.All.TryGetValue(key, out var definition) || !definition.AllowsBranch)
        {
            return Result.Failure(Errors.Validation(("key", definition is null ? "SETTINGS.UNKNOWN_KEY" : "SETTINGS.NOT_OVERRIDABLE")));
        }

        return await db.TransactAsync(async s =>
        {
            await LockAsync(s, actor.OrganizationId);
            var before = (await ViewAsync(s, actor.OrganizationId, branchId)).Items.Single(i => i.Key == key);
            if (await s.ExecuteAsync("DELETE FROM org.branch_settings WHERE organization_id = @o AND branch_id = @b AND key = @k", ("o", actor.OrganizationId), ("b", branchId), ("k", key)) == 0)
            {
                return Result.Success();
            }

            await AuditAsync(s, actor, branchId, key, before.Value, before.InheritedValue);
            return await HasWindowConflictAsync(s, actor.OrganizationId) ? Result.Failure(WindowConflict) : Result.Success();
        }, cancellationToken);
    }

    private static Error WindowConflict => Errors.Validation((SettingsRegistry.DoNotSell, "ORG.SETTING_CONFLICT"));

    private static string? Check(string key, JsonElement value, Guid? branchId)
    {
        if (!SettingsRegistry.All.TryGetValue(key, out var definition))
        {
            return "SETTINGS.UNKNOWN_KEY";
        }

        if (branchId is null ? !definition.AllowsOrganization : !definition.AllowsBranch)
        {
            return branchId is null ? "SETTINGS.READ_ONLY" : "SETTINGS.NOT_OVERRIDABLE";
        }

        return definition.IsValid(value) ? null : "SETTINGS.INVALID_VALUE";
    }

    /// <summary>One settings change at a time per organization: a setting without a row has nothing else to lock.</summary>
    private static Task<int> LockAsync(DbSession s, Guid organizationId)
        => s.ExecuteAsync("SELECT 1 FROM org.organizations WHERE id = @o FOR NO KEY UPDATE", ("o", organizationId));

    private async Task<bool> IsActiveTaxCategoryAsync(DbSession s, Guid organizationId, Guid id)
    {
        foreach (var check in taxCategories)
        {
            if (await check.IsActiveAsync(s.Transaction!, organizationId, id, s.Ct))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>BR-02-022: in every branch the do-not-sell window is at most the near-expiry threshold, whichever level the two values come from.</summary>
    private static async Task<bool> HasWindowConflictAsync(DbSession s, Guid organizationId)
    {
        var rows = (await s.QueryAsync("""
            SELECT NULL::uuid, key, value::text FROM org.organization_settings WHERE organization_id = @o AND key IN ('NearExpiryThresholdDays', 'DoNotSellWindowDays')
            UNION ALL
            SELECT branch_id, key, value::text FROM org.branch_settings WHERE organization_id = @o AND key IN ('NearExpiryThresholdDays', 'DoNotSellWindowDays')
            """, r => (Branch: r.IsDBNull(0) ? Guid.Empty : r.GetGuid(0), Key: r.GetString(1), Days: int.Parse(r.GetString(2), System.Globalization.CultureInfo.InvariantCulture)),
            ("o", organizationId))).ToDictionary(r => (r.Branch, r.Key), r => r.Days);
        int Days(Guid branch, string key) => rows.TryGetValue((branch, key), out var own) ? own
            : rows.TryGetValue((Guid.Empty, key), out var inherited) ? inherited
            : SettingsRegistry.All[key].Default.GetInt32();
        return rows.Keys.Select(k => k.Branch).Append(Guid.Empty).Any(b => Days(b, SettingsRegistry.DoNotSell) > Days(b, SettingsRegistry.NearExpiry));
    }

    private static Task AuditAsync(DbSession s, Actor actor, Guid? branchId, string key, JsonElement before, JsonElement after)
        => s.AuditAsync(actor, branchId is null ? "SETTINGS.ORGANIZATION_SETTING_CHANGED" : "SETTINGS.BRANCH_SETTING_CHANGED", "Setting", branchId ?? actor.OrganizationId,
            new Dictionary<string, JsonElement> { [key] = before }, new Dictionary<string, JsonElement> { [key] = after }, branchId);

    private static async Task<SettingsView> ViewAsync(DbSession s, Guid organizationId, Guid? branchId)
    {
        static Row Map(Npgsql.NpgsqlDataReader r) => new(r.GetString(0), JsonSerializer.Deserialize<JsonElement>(r.GetString(1)), r.GetString(2));
        var organization = await s.QueryAsync("SELECT key, value::text, xmin::text FROM org.organization_settings WHERE organization_id = @o ORDER BY key", Map, ("o", organizationId));
        var branch = branchId is null ? [] : await s.QueryAsync("SELECT key, value::text, xmin::text FROM org.branch_settings WHERE organization_id = @o AND branch_id = @b ORDER BY key", Map, ("o", organizationId), ("b", branchId));

        var items = SettingsRegistry.All.Values.Where(d => branchId is not null || d.AllowsOrganization).Select(d =>
        {
            var organizationRow = organization.Find(r => r.Key == d.Key);
            var branchRow = branch.Find(r => r.Key == d.Key);
            var inherited = branchId is null ? d.Default : organizationRow?.Value ?? d.Default;
            var source = branchRow is not null ? SettingSource.Branch : organizationRow is not null ? SettingSource.Organization : SettingSource.Default;
            return new EffectiveSetting(d.Key, branchRow?.Value ?? organizationRow?.Value ?? d.Default, source.ToString(), inherited, branchId is null || d.AllowsBranch);
        }).ToList();

        // The ETag covers the rows this level owns. xmin also changes when a removed value is set again.
        var versions = string.Join(',', (branchId is null ? organization : branch).Select(r => $"{r.Key}:{r.Version}"));
        return new SettingsView(branchId, $"\"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(versions)))[..16]}\"", items);
    }
}
