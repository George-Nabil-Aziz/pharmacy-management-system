using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.BuildingBlocks.Infrastructure.Audit;

public static class AuditExtensions
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Records a sensitive operation (SPEC-10 §8.3 event code) in the session's transaction. Pass only the fields that
    /// matter; never passwords, tokens or medical values.
    /// </summary>
    public static Task AuditAsync(this DbSession s, Actor actor, string action, string entityType, Guid entityId, object? before = null, object? after = null, Guid? branchId = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(actor);
        return AuditWriter.WriteAsync(s.Connection, s.Transaction ?? throw new InvalidOperationException("Audit needs the transaction of the change."),
            new AuditEntry(actor.OrganizationId, branchId, actor.UserId, action, entityType, entityId,
                before is null ? null : JsonSerializer.Serialize(before, Json), after is null ? null : JsonSerializer.Serialize(after, Json), actor.CorrelationId), s.Ct);
    }
}
