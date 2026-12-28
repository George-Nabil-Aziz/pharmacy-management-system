using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <summary>
/// Seals the committed entries of the audit log into the chain of their organization (US-10-03, FR-10-009), at every tick of the jobs. The
/// business transaction only inserts its entry, so it never waits for the chain. An entry that is committed late gets the next number:
/// the order of the chain is the order of sealing (BR-10-004).
/// </summary>
public sealed class AuditSealingJob(Db db, TimeProvider clock) : IBackgroundJob
{
    private const int BatchSize = 5000;

    internal const string ContentColumns = """
        id, organization_id, branch_id, action, actor_type, actor_user_id, entity_type, entity_id, before_json::text AS before, after_json::text AS after, ip_address::text AS ip, user_agent, correlation_id, occurred_at
        """;

    private sealed record Head(long Sequence, string Hash);

    public string Name => "platform.audit-sealing";

    public TimeSpan Interval => TimeSpan.FromSeconds(10); // the scheduler wakes up every 30 seconds

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        List<Guid> organizations;
        await using (var s = await db.OpenAsync(cancellationToken))
        {
            organizations = await s.QueryAsync("SELECT DISTINCT organization_id FROM platform.audit_logs WHERE sealed_at IS NULL", r => r.GetGuid(0));
        }

        foreach (var organization in organizations)
        {
            while ((await db.TransactAsync(s => SealAsync(s, organization), cancellationToken)).Value == BatchSize)
            {
            }
        }
    }

    internal static SealedContent Read(NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<Guid>("organization_id"), r.Get<Guid?>("branch_id"), r.Get<string>("action")!, r.Get<string>("actor_type")!, r.Get<Guid?>("actor_user_id"),
        r.Get<string>("entity_type")!, r.Get<Guid>("entity_id"), r.Get<string>("before"), r.Get<string>("after"), r.Get<string>("ip"), r.Get<string>("user_agent"),
        r.Get<string>("correlation_id")!, r.Get<DateTime>("occurred_at"));

    private async Task<Result<int>> SealAsync(DbSession s, Guid organization)
    {
        // The lock on the head lets one sealer work at a time; of the entries it only sees committed ones. When somebody changed the table so
        // that it goes on after the head, the chain goes on after it too: the verification reports that, and new entries still get their seal.
        var now = clock.GetUtcNow();
        await s.ExecuteAsync("INSERT INTO platform.audit_chain_heads (organization_id, last_sequence, last_hash, last_sealed_at) VALUES (@o, 0, @genesis, @now) ON CONFLICT DO NOTHING",
            ("o", organization), ("genesis", AuditChain.Genesis), ("now", now));
        var head = (await s.FirstAsync("SELECT last_sequence, last_hash FROM platform.audit_chain_heads WHERE organization_id = @o FOR UPDATE", r => new Head(r.GetInt64(0), r.GetString(1)), ("o", organization)))!;
        head = await s.FirstAsync("SELECT chain_sequence, hash FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence > @n ORDER BY chain_sequence DESC LIMIT 1",
            r => new Head(r.GetInt64(0), r.GetString(1)), ("o", organization), ("n", head.Sequence)) ?? head;
        var entries = await s.QueryAsync($"SELECT {ContentColumns} FROM platform.audit_logs WHERE organization_id = @o AND sealed_at IS NULL ORDER BY occurred_at, id LIMIT @n", Read, ("o", organization), ("n", BatchSize));
        if (entries.Count == 0)
        {
            return Result<int>.Success(0);
        }

        var (ids, sequences, previous, hashes) = (new Guid[entries.Count], new long[entries.Count], new string[entries.Count], new string[entries.Count]);
        foreach (var (i, entry) in entries.Index())
        {
            var hash = AuditChain.Hash(entry, head.Sequence + 1, head.Hash);
            (ids[i], sequences[i], previous[i], hashes[i]) = (entry.Id, head.Sequence + 1, head.Hash, hash);
            head = new Head(head.Sequence + 1, hash);
        }

        await s.ExecuteAsync("""
            UPDATE platform.audit_logs a SET chain_sequence = v.sequence, previous_hash = v.previous, hash = v.hash, sealed_at = @now
            FROM unnest(@ids, @sequences, @previous, @hashes) AS v (id, sequence, previous, hash) WHERE a.id = v.id
            """, ("now", now), ("ids", ids), ("sequences", sequences), ("previous", previous), ("hashes", hashes));
        await s.ExecuteAsync("UPDATE platform.audit_chain_heads SET last_sequence = @n, last_hash = @h, last_sealed_at = @now WHERE organization_id = @o",
            ("n", head.Sequence), ("h", head.Hash), ("now", now), ("o", organization));
        return Result<int>.Success(entries.Count);
    }
}
