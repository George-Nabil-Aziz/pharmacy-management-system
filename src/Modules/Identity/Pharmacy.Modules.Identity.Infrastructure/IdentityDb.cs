using System.Text.Json;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>Database helpers shared by the identity services.</summary>
internal static class IdentityDb
{
    /// <summary>
    /// Like <see cref="Db.TransactAsync{T}"/>, but a refusal commits too: counted failures, denied overrides and the
    /// revocation after token reuse must survive the failed request (BR-01-018). Return the refusal before changing
    /// anything else.
    /// </summary>
    public static async Task<Result<T>> CommitAlwaysAsync<T>(this Db db, Func<DbSession, Task<Result<T>>> operation, CancellationToken cancellationToken)
        => (await db.TransactAsync(async s => Result<Result<T>>.Success(await operation(s)), cancellationToken)).Value!;

    /// <summary>Audits something a user did to their own account while no <c>Actor</c> exists (login, reset by e-mail, ...).</summary>
    public static Task AuditOwnAsync(this DbSession s, Guid organizationId, Guid userId, string action, string? correlationId, object? after = null)
        => AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(organizationId, null, userId, action, "User", userId,
            null, after is null ? null : JsonSerializer.Serialize(after, JsonSerializerOptions.Web), correlationId ?? Guid.NewGuid().ToString("N")), s.Ct);
}
