using System.Text.Json;
using System.Text.Json.Nodes;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Infrastructure.Database;

/// <summary>
/// Runs a business operation at most once per <c>Idempotency-Key</c> (API-DESIGN §9, CS-11).
/// <para>
/// Guarantee: the record of the key and the result are written in the <b>same transaction</b> as the operation. There is
/// no moment where the operation is committed and its result is not, so a crash at any point leaves either both (a retry
/// replays the result) or neither (a retry runs the operation).
/// </para>
/// <para>
/// Parallel duplicates: the first statement inserts the key, and the primary key makes every other request with that key
/// wait until the first transaction ends. If it commits they replay its result; if it rolls back the next one runs the
/// operation. A wait longer than the lock timeout of 3 seconds gives 503, and the client may retry with the same key.
/// </para>
/// <para>Failures and exceptions roll the record back as well, so a failed attempt never blocks a later one. A failure that is committed (<see cref="DbSession.CommitFailure"/>) deletes it.</para>
/// </summary>
public static class Idempotency
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Like <see cref="Db.TransactAsync{T}"/>, but at most once per key. <typeparamref name="T"/> is what the endpoint
    /// answers with. It is stored as JSON and must survive the round trip completely, so an ETag has to be a normal
    /// property (not <c>[JsonIgnore]</c>).
    /// </summary>
    public static Task<Result<T>> TransactOnceAsync<T>(this Db db, IdempotentRequest request, Func<DbSession, Task<Result<T>>> operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(operation);
        return db.TransactAsync(async s =>
        {
            // DO UPDATE (not DO NOTHING) waits for a concurrent duplicate and then returns its row in the same statement.
            var record = (await s.FirstAsync("""
                INSERT INTO platform.idempotency_records AS r (organization_id, user_id, key, endpoint, request_hash)
                VALUES (@o, @u, @k, @e, @h)
                ON CONFLICT (organization_id, user_id, key) DO UPDATE SET endpoint = r.endpoint
                RETURNING r.request_hash, r.response::text
                """, r => new Record(r.GetFieldValue<byte[]>(0), r.IsDBNull(1) ? null : r.GetString(1)),
                ("o", request.OrganizationId), ("u", request.UserId), ("k", request.Key), ("e", request.Endpoint), ("h", request.Hash)))!;

            if (!record.Hash.AsSpan().SequenceEqual(request.Hash))
            {
                return Result<T>.Failure(new Error("COMMON.IDEMPOTENCY_KEY_REUSED", "This Idempotency-Key was already used for a different request.", ErrorKind.Unprocessable));
            }

            if (record.Response is not null) // committed by an earlier request; a new row has no response yet
            {
                request.Replayed = true;
                return Result<T>.Success(JsonSerializer.Deserialize<T>(record.Response, Json)!);
            }

            var result = await operation(s);
            if (result.IsSuccess)
            {
                await s.ExecuteAsync("UPDATE platform.idempotency_records SET response = @r::jsonb WHERE organization_id = @o AND user_id = @u AND key = @k",
                    ("r", JsonSerializer.Serialize(result.Value, Json)), ("o", request.OrganizationId), ("u", request.UserId), ("k", request.Key));
            }
            else if (s.CommitsFailure)
            {
                await s.ExecuteAsync("DELETE FROM platform.idempotency_records WHERE organization_id = @o AND user_id = @u AND key = @k",
                    ("o", request.OrganizationId), ("u", request.UserId), ("k", request.Key));
            }

            return result;
        }, cancellationToken);
    }

    /// <summary>
    /// Changes stored results that contain an id, for data that must not be sent again. The keys stay, so a repeated request still does
    /// nothing. Results are kept for one day only.
    /// </summary>
    public static async Task EditResponsesAsync(DbSession s, Guid organizationId, Guid containedId, Action<JsonNode> edit)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(edit);
        var records = await s.QueryAsync("SELECT user_id, key, response::text FROM platform.idempotency_records WHERE organization_id = @o AND response::text LIKE '%' || @id || '%' FOR UPDATE",
            r => (User: r.GetGuid(0), Key: r.GetGuid(1), Response: r.GetString(2)), ("o", organizationId), ("id", containedId.ToString()));
        foreach (var (user, key, response) in records)
        {
            var node = JsonNode.Parse(response)!;
            edit(node);
            await s.ExecuteAsync("UPDATE platform.idempotency_records SET response = @r::jsonb WHERE organization_id = @o AND user_id = @u AND key = @k",
                ("r", node.ToJsonString()), ("o", organizationId), ("u", user), ("k", key));
        }
    }

    private sealed record Record(byte[] Hash, string? Response);
}
