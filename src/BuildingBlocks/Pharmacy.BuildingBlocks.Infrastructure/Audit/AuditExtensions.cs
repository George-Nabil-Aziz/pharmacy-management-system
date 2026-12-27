using System.Text.Json;
using System.Text.Json.Nodes;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.BuildingBlocks.Infrastructure.Audit;

public static class AuditExtensions
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Records a sensitive operation (SPEC-10 §8.3 event code) in the session's transaction. Pass only the fields that
    /// matter; never passwords, tokens or medical values. Of an update only the fields that changed are stored (FR-10-003).
    /// </summary>
    public static Task AuditAsync(this DbSession s, Actor actor, string action, string entityType, Guid entityId, object? before = null, object? after = null, Guid? branchId = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        return AuditWriter.WriteAsync(s.Connection, Required(s), Entry(actor, action, entityType, entityId, before, after, branchId), s.Ct);
    }

    /// <summary>The entries of many changes in few round trips, for imports.</summary>
    public static Task AuditManyAsync(this DbSession s, IEnumerable<AuditEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(s);
        return AuditWriter.WriteManyAsync(s.Connection, Required(s), entries, s.Ct);
    }

    /// <summary>What <see cref="AuditAsync"/> writes, for <see cref="AuditManyAsync"/>.</summary>
    public static AuditEntry Entry(Actor actor, string action, string entityType, Guid entityId, object? before = null, object? after = null, Guid? branchId = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var (old, now) = Changed(before, after);
        return new AuditEntry(actor.OrganizationId, branchId, actor.UserId, action, entityType, entityId, old?.ToJsonString(Json), now?.ToJsonString(Json), actor.CorrelationId);
    }

    private static Npgsql.NpgsqlTransaction Required(DbSession s) => s.Transaction ?? throw new InvalidOperationException("Audit needs the transaction of the change.");

    /// <summary>A list is stored under the name <c>items</c>, because an entry consists of named fields.</summary>
    private static (JsonObject? Before, JsonObject? After) Changed(object? before, object? after)
    {
        var (old, now) = (Fields(before), Fields(after));
        if (old is not null && now is not null)
        {
            foreach (var name in old.Select(f => f.Key).Where(now.ContainsKey).ToList())
            {
                if (JsonNode.DeepEquals(old[name], now[name]))
                {
                    old.Remove(name);
                    now.Remove(name);
                }
            }
        }

        return (old, now);
    }

    private static JsonObject? Fields(object? value) => JsonSerializer.SerializeToNode(value, Json) switch
    {
        null => null,
        JsonObject fields => fields,
        var list => new JsonObject { ["items"] = list },
    };
}
