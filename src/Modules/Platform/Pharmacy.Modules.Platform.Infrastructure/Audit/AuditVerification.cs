using System.Globalization;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <param name="Full">From the first entry. Otherwise from the last good check on, which is faster.</param>
public sealed record VerificationRequest(bool Full = false);

/// <param name="Trigger">Scheduled or OnDemand.</param>
/// <param name="Result">Running, Passed or Failed.</param>
public sealed record ChainVerification(
    Guid Id, string Trigger, bool Full, Guid? RequestedBy, string Result, long? FromSequence, long? ToSequence, long EntriesChecked, long? FirstFailingSequence, string? FailureReason,
    DateTimeOffset StartedAt, DateTimeOffset? CompletedAt)
{
    [JsonIgnore]
    public Guid OrganizationId { get; init; }
}

/// <param name="LastHash">Whoever writes it down can prove later that everything up to this entry is unchanged.</param>
/// <param name="Unsealed">Entries that wait for the next run of the sealing job.</param>
public sealed record ChainState(long LastSequence, string? LastHash, DateTimeOffset? LastSealedAt, long Unsealed);

/// <summary>Checks the chain of the audit log against its entries (US-10-03, FR-10-010, FR-10-011).</summary>
public sealed partial class AuditVerification(Db db, IDomainEventPublisher events, TimeProvider clock, ILogger<AuditVerification> logger)
{
    private const int BatchSize = 10_000;
    private static readonly TimeSpan LongestUnsealed = TimeSpan.FromMinutes(15);
    private static readonly Error AlreadyRunning = new("AUDIT.VERIFICATION_ALREADY_RUNNING", "A check of the audit log is already running.", ErrorKind.Conflict);
    private static readonly Error NotFound = new("COMMON.NOT_FOUND", "The check was not found.", ErrorKind.NotFound);

    private const string Select = "SELECT id, trigger, is_full, requested_by, result, from_sequence, to_sequence, entries_checked, first_failing_sequence, failure_reason, started_at, completed_at, organization_id FROM platform.audit_chain_verifications";

    private sealed record Point(long Sequence, string Hash);

    private sealed record Sealed(SealedContent Content, long Sequence, string PreviousHash, string Hash);

    private sealed record Outcome(long From, Point Last, long Checked, long? FirstFailing, string? Reason);

    /// <summary>Asks for a check. The job makes it at its next tick, right after sealing.</summary>
    public async Task<Result<ChainVerification>> RequestAsync(Actor actor, bool full, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return await StartAsync(actor.OrganizationId, "OnDemand", full, actor.UserId, ct) is { } started
            ? Result<ChainVerification>.Success(started)
            : Result<ChainVerification>.Failure(AlreadyRunning);
    }

    /// <summary>Null when another check of the organization is running; the database decides, so also of two simultaneous requests.</summary>
    internal async Task<ChainVerification?> StartAsync(Guid organizationId, string trigger, bool full, Guid? requestedBy, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        await using var s = await db.OpenAsync(ct);
        return await s.ExecuteAsync("""
            INSERT INTO platform.audit_chain_verifications (id, organization_id, trigger, is_full, requested_by, started_at) VALUES (@id, @o, @trigger, @full, @by, @now)
            ON CONFLICT (organization_id) WHERE result = 'Running' DO NOTHING
            """, ("id", id), ("o", organizationId), ("trigger", trigger), ("full", full), ("by", requestedBy), ("now", clock.GetUtcNow())) == 0 ? null
            : await s.FirstAsync(Select + " WHERE id = @id", Map, ("id", id));
    }

    public async Task<Result<Page<ChainVerification>>> ListAsync(Actor actor, int? page, int? pageSize, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var paging = Paging.From(page, pageSize);
        if (!paging.IsSuccess)
        {
            return Result<Page<ChainVerification>>.Failure(paging.Error!);
        }

        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM platform.audit_chain_verifications WHERE organization_id = @o", ("o", actor.OrganizationId));
        var items = await s.QueryAsync(Select + " WHERE organization_id = @o ORDER BY started_at DESC, id DESC LIMIT @take OFFSET @skip", Map,
            ("o", actor.OrganizationId), ("take", paging.Value!.Size), ("skip", paging.Value.Offset));
        return Result<Page<ChainVerification>>.Success(new Page<ChainVerification>(items, paging.Value.Number, paging.Value.Size, total));
    }

    public async Task<Result<ChainVerification>> GetAsync(Actor actor, Guid id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        return await s.FirstAsync(Select + " WHERE organization_id = @o AND id = @id", Map, ("o", actor.OrganizationId), ("id", id)) is { } found
            ? Result<ChainVerification>.Success(found)
            : Result<ChainVerification>.Failure(NotFound);
    }

    public async Task<ChainState> StateAsync(Actor actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(ct);
        var unsealed = await s.ScalarAsync<long>("SELECT count(*) FROM platform.audit_logs WHERE organization_id = @o AND sealed_at IS NULL", ("o", actor.OrganizationId));
        return await s.FirstAsync("SELECT last_sequence, last_hash, last_sealed_at FROM platform.audit_chain_heads WHERE organization_id = @o",
            r => new ChainState(r.GetInt64(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), unsealed), ("o", actor.OrganizationId)) ?? new ChainState(0, null, null, unsealed);
    }

    /// <summary>Checks that somebody asked for, or that a restart interrupted.</summary>
    internal async Task<List<ChainVerification>> RunningAsync(CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await s.QueryAsync(Select + " WHERE result = 'Running' ORDER BY started_at", Map);
    }

    internal async Task ExecuteAsync(ChainVerification verification, CancellationToken ct)
    {
        var outcome = await CheckAsync(verification, ct);
        await db.TransactAsync(async s =>
        {
            var passed = outcome.Reason is null;
            await s.ExecuteAsync("""
                UPDATE platform.audit_chain_verifications SET result = @result, from_sequence = @from, to_sequence = @to, to_hash = @hash, entries_checked = @checked, first_failing_sequence = @failing,
                       failure_reason = @reason, completed_at = @now
                WHERE id = @id
                """, ("result", passed ? "Passed" : "Failed"), ("from", outcome.From), ("to", outcome.Last.Sequence), ("hash", outcome.Last.Hash), ("checked", outcome.Checked), ("failing", outcome.FirstFailing),
                ("reason", outcome.Reason), ("now", clock.GetUtcNow()), ("id", verification.Id));
            var details = JsonSerializerText(new { verification.Trigger, verification.Full, fromSequence = outcome.From, toSequence = outcome.Last.Sequence, entriesChecked = outcome.Checked, firstFailingSequence = outcome.FirstFailing, failureReason = outcome.Reason });
            await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(verification.OrganizationId, null, verification.RequestedBy,
                passed ? "AUDIT.CHAIN_VERIFIED" : "AUDIT.CHAIN_VERIFICATION_FAILED", "AuditChainVerification", verification.Id, null, details, verification.Id.ToString("N")), s.Ct);
            if (!passed)
            {
                await events.PublishAsync(new NotificationRequested(s.Transaction!, verification.OrganizationId, null, NotificationType.AuditChainIntegrityFailure,
                    new Dictionary<string, object?> { ["sequence"] = outcome.FirstFailing?.ToString(CultureInfo.InvariantCulture) ?? "-" }, "AuditChainVerification", verification.Id), s.Ct);
            }

            return Result.Success();
        }, ct);

        // The log file is outside the database: whoever rewrites the whole chain there does not reach the hashes noted here.
        if (outcome.Reason is null)
        {
            LogPassed(logger, verification.OrganizationId, outcome.Last.Sequence, outcome.Last.Hash);
        }
        else
        {
            LogFailed(logger, verification.OrganizationId, outcome.Reason, outcome.FirstFailing);
        }
    }

    private async Task<Outcome> CheckAsync(ChainVerification verification, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync(ct);
        await using var snapshot = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct); // one moment for the head and all entries
        var s = new DbSession(connection, snapshot, ownsConnection: false, ct);
        var o = ("o", (object?)verification.OrganizationId);

        var head = await s.FirstAsync("SELECT last_sequence, last_hash FROM platform.audit_chain_heads WHERE organization_id = @o", r => new Point(r.GetInt64(0), r.GetString(1)), o) ?? new Point(0, AuditChain.Genesis);
        var checkpoint = await s.FirstAsync("""
            SELECT to_sequence, to_hash FROM platform.audit_chain_verifications WHERE organization_id = @o AND result = 'Passed' ORDER BY to_sequence DESC, started_at DESC LIMIT 1
            """, r => new Point(r.GetInt64(0), r.GetString(1)), o) ?? new Point(0, AuditChain.Genesis);
        var last = verification.Full ? new Point(0, AuditChain.Genesis) : checkpoint;
        var (from, checkedEntries) = (last.Sequence + 1, 0L);
        Outcome Failed(long? sequence, string reason) => new(from, last, checkedEntries, sequence, reason);

        while (true)
        {
            var batch = await s.QueryAsync($"""
                SELECT {AuditSealingJob.ContentColumns}, chain_sequence, previous_hash, hash FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence > @n ORDER BY chain_sequence LIMIT @take
                """, r => new Sealed(AuditSealingJob.Read(r), r.Get<long>("chain_sequence"), r.Get<string>("previous_hash")!, r.Get<string>("hash")!), o, ("n", last.Sequence), ("take", BatchSize));
            foreach (var entry in batch)
            {
                if (entry.Sequence != last.Sequence + 1)
                {
                    return Failed(last.Sequence + 1, "SequenceGap");
                }

                if (AuditChain.Hash(entry.Content, entry.Sequence, entry.PreviousHash) != entry.Hash)
                {
                    return Failed(entry.Sequence, "HashMismatch");
                }

                if (entry.PreviousHash != last.Hash)
                {
                    return Failed(entry.Sequence, "BrokenLink");
                }

                last = new Point(entry.Sequence, entry.Hash);
                checkedEntries++;
            }

            if (batch.Count < BatchSize)
            {
                break;
            }
        }

        if (last.Sequence < Math.Max(head.Sequence, checkpoint.Sequence))
        {
            return Failed(last.Sequence + 1, "SequenceGap"); // the newest entries were deleted
        }

        // The entry at which the last good check ended must still be the same: a chain that somebody wrote again from the start fits together too.
        if (checkpoint.Sequence > 0 && await s.ScalarAsync<string>("SELECT hash FROM platform.audit_logs WHERE organization_id = @o AND chain_sequence = @n", o, ("n", checkpoint.Sequence)) != checkpoint.Hash)
        {
            return Failed(checkpoint.Sequence, "BrokenLink");
        }

        if (last != head)
        {
            return Failed(head.Sequence + 1, "HeadMismatch");
        }

        var backlog = await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM platform.audit_logs WHERE organization_id = @o AND sealed_at IS NULL AND occurred_at < @t)", o, ("t", clock.GetUtcNow() - LongestUnsealed));
        return backlog ? Failed(null, "UnsealedBacklog") : new Outcome(from, last, checkedEntries, null, null);
    }

    private static string JsonSerializerText(object value) => System.Text.Json.JsonSerializer.Serialize(value, System.Text.Json.JsonSerializerOptions.Web);

    private static ChainVerification Map(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetBoolean(2), r.Get<Guid?>("requested_by"), r.GetString(4), r.Get<long?>("from_sequence"), r.Get<long?>("to_sequence"), r.GetInt64(7), r.Get<long?>("first_failing_sequence"),
        r.Get<string>("failure_reason"), r.GetFieldValue<DateTimeOffset>(10), r.Get<DateTimeOffset?>("completed_at")) { OrganizationId = r.GetGuid(12) };

    [LoggerMessage(Level = LogLevel.Information, Message = "The audit log of {OrganizationId} is unchanged up to entry {Sequence} with hash {Hash}")]
    private static partial void LogPassed(ILogger logger, Guid organizationId, long sequence, string hash);

    [LoggerMessage(Level = LogLevel.Critical, Message = "THE AUDIT LOG of {OrganizationId} FAILED ITS CHECK: {Reason}, first at entry {Sequence}")]
    private static partial void LogFailed(ILogger logger, Guid organizationId, string reason, long? sequence);
}
