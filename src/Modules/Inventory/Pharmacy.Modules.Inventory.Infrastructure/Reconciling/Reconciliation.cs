using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Inventory.Domain;
using Pharmacy.Modules.Inventory.Infrastructure.Ledger;

namespace Pharmacy.Modules.Inventory.Infrastructure.Reconciling;

/// <param name="RequestedBy">Null for the nightly run.</param>
/// <param name="NewFindings">Problems that the run before did not have.</param>
public sealed record ReconciliationRun(Guid Id, DateOnly BusinessDate, DateTimeOffset RunAt, Guid? RequestedBy, int BatchesChecked, int OpenFindings, int NewFindings);

public sealed record ReconciliationFinding(
    Guid Id, Guid BranchId, Guid BatchId, string BatchNumber, Guid MedicineId, string CheckCode, string ExpectedValue, string ActualValue, Guid FirstRunId, DateTimeOffset FirstDetectedAt, DateTimeOffset? ResolvedAt);

/// <summary>
/// Compares every balance with its ledger (US-04-18). It reports differences and never changes stock: a difference means that
/// something wrote past the posting service, and a person has to find out what.
/// </summary>
public sealed class Reconciliation(Db db, StockBranches branches, IDomainEventPublisher events)
{
    private sealed record Difference(Guid BranchId, Guid BatchId, string Check, string Expected, string Actual);

    // One statement, so one snapshot: postings that run at the same time are seen completely or not at all, and nothing is
    // locked. A batch that expired today is not a finding, because the expiry job may not have run yet. The
    // expected reservation is what the documents hold (stock_reservations). A missing balance row counts as a balance of 0.
    private const string Differences = """
        WITH chain AS (
            SELECT batch_id, batch_sequence, quantity_delta, balance_after, row_number() OVER w AS position, COALESCE(lag(balance_after) OVER w, 0) AS before
            FROM inventory.stock_movements WHERE organization_id = @o WINDOW w AS (PARTITION BY batch_id ORDER BY batch_sequence)),
        ledger AS (
            SELECT batch_id, sum(quantity_delta) AS total, count(*) AS movements, max(batch_sequence) AS last_sequence,
                (array_agg(balance_after ORDER BY batch_sequence DESC))[1] AS last_balance, bool_and(balance_after = before + quantity_delta) AS chained
            FROM chain GROUP BY batch_id),
        state AS (
            SELECT b.id, b.branch_id, b.status, COALESCE(l.on_hand, 0) AS on_hand, COALESCE(l.reserved, 0) AS reserved, COALESCE(v.held, 0) AS held, COALESCE(l.last_movement_sequence, 0) AS last_movement_sequence, COALESCE(g.total, 0) AS total, COALESCE(g.movements, 0) AS movements,
                COALESCE(g.last_sequence, 0) AS last_sequence, COALESCE(g.last_balance, 0) AS last_balance, COALESCE(g.chained, true) AS chained,
                CASE WHEN b.quarantined_at IS NOT NULL THEN 'Quarantined' WHEN b.expiry_date <= t.today THEN 'Expired' WHEN COALESCE(l.on_hand, 0) = 0 THEN 'Depleted' ELSE 'Active' END AS derived,
                b.quarantined_at IS NULL AND b.expiry_date = t.today AS expires_today
            FROM inventory.batches b
            LEFT JOIN inventory.batch_balances l ON l.batch_id = b.id
            JOIN unnest(@branches, @dates) AS t (branch_id, today) ON t.branch_id = b.branch_id
            LEFT JOIN ledger g ON g.batch_id = b.id
            LEFT JOIN (SELECT batch_id, sum(quantity) AS held FROM inventory.stock_reservations WHERE organization_id = @o GROUP BY batch_id) v ON v.batch_id = b.id
            WHERE b.organization_id = @o)
        SELECT branch_id, id, 'ON_HAND_SUM', total::text, on_hand::text FROM state WHERE total <> on_hand
        UNION ALL SELECT branch_id, id, 'BALANCE_AFTER', on_hand::text, last_balance::text FROM state WHERE last_balance <> on_hand OR NOT chained
        UNION ALL SELECT branch_id, id, 'SEQUENCE_GAP', movements::text, (CASE WHEN movements <> last_sequence THEN last_sequence ELSE last_movement_sequence END)::text FROM state WHERE movements <> last_sequence OR last_sequence <> last_movement_sequence
        UNION ALL SELECT branch_id, id, 'RESERVED_SUM', held::text, reserved::text FROM state WHERE reserved <> held
        UNION ALL SELECT branch_id, id, 'STATUS_DERIVATION', derived, status FROM state WHERE derived <> status AND NOT expires_today
        """;

    /// <param name="actor">The user who asked for the run; null for the nightly job.</param>
    public async Task<Result<ReconciliationRun>> RunAsync(Guid organizationId, Actor? actor, CancellationToken ct)
    {
        var active = (await branches.ActiveAsync(ct)).Select(b => b.Context).Where(c => c.OrganizationId == organizationId).ToList();
        if (active.Count == 0)
        {
            return Result<ReconciliationRun>.Failure(InventoryErrors.NothingToReconcile);
        }

        return await db.TransactAsync(async s =>
        {
            if (!await s.ScalarAsync<bool>("SELECT pg_try_advisory_xact_lock(hashtextextended('inventory.reconciliation' || @o, 0))", ("o", organizationId.ToString())))
            {
                return Result<ReconciliationRun>.Failure(InventoryErrors.InvalidTransition("Running"));
            }

            // Asked again under the lock: another instance of the job may have finished since the first look.
            if (actor is null && await HasNightlyRunAsync(s, organizationId, active[0].BusinessDate))
            {
                return Result<ReconciliationRun>.Failure(InventoryErrors.InvalidTransition("Done"));
            }

            var found = await s.QueryAsync(Differences, r => new Difference(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4)),
                ("o", organizationId), ("branches", active.Select(c => c.BranchId).ToArray()), ("dates", active.Select(c => c.BusinessDate).ToArray()));
            var run = new ReconciliationRun(Guid.CreateVersion7(), active[0].BusinessDate, active[0].At, actor?.UserId,
                (int)await s.ScalarAsync<long>("SELECT count(*) FROM inventory.batches WHERE organization_id = @o", ("o", organizationId)), found.Count, 0);
            await s.ExecuteAsync("""
                INSERT INTO inventory.reconciliation_runs (id, organization_id, business_date, run_at, requested_by, batches_checked, open_findings, new_findings) VALUES (@id, @o, @date, @at, @u, @batches, @open, 0)
                """, ("id", run.Id), ("o", organizationId), ("date", run.BusinessDate), ("at", run.RunAt.UtcDateTime), ("u", run.RequestedBy), ("batches", run.BatchesChecked), ("open", run.OpenFindings));
            var news = await StoreAsync(s, organizationId, run, found);
            await s.ExecuteAsync("UPDATE inventory.reconciliation_runs SET new_findings = @n WHERE id = @id", ("n", news.Count), ("id", run.Id));
            foreach (var branch in news.GroupBy(d => d.BranchId))
            {
                await events.PublishAsync(new NotificationRequested(s.Transaction!, organizationId, branch.Key, NotificationType.ReconciliationDriftDetected,
                    new Dictionary<string, object?> { ["batchCount"] = branch.Select(d => d.BatchId).Distinct().Count(), ["businessDate"] = active.Single(c => c.BranchId == branch.Key).BusinessDate },
                    EventKey: $"{run.Id}:{branch.Key}"), s.Ct);
            }

            if (actor is not null)
            {
                await s.AuditAsync(actor, "INVENTORY.RECONCILIATION_REQUESTED", "ReconciliationRun", run.Id, after: new { run.BatchesChecked, run.OpenFindings, newFindings = news.Count });
            }

            if (news.Count > 0)
            {
                await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(organizationId, null, actor?.UserId ?? Guid.Empty, "INVENTORY.RECONCILIATION_DRIFT_DETECTED", "ReconciliationRun", run.Id, null,
                    System.Text.Json.JsonSerializer.Serialize(new { newFindings = news.Count, batchIds = news.Select(d => d.BatchId).Distinct().Take(100) }), actor?.CorrelationId ?? "job"), s.Ct);
            }

            return Result<ReconciliationRun>.Success(run with { NewFindings = news.Count });
        }, ct);
    }

    /// <summary>Keeps a finding that is still there, closes one that is gone and returns the new ones.</summary>
    private static async Task<List<Difference>> StoreAsync(DbSession s, Guid organizationId, ReconciliationRun run, List<Difference> found)
    {
        (string, object?)[] parameters =
        [
            ("o", organizationId), ("run", run.Id), ("at", run.RunAt.UtcDateTime), ("branches", found.Select(d => d.BranchId).ToArray()), ("batches", found.Select(d => d.BatchId).ToArray()),
            ("checks", found.Select(d => d.Check).ToArray()), ("expected", found.Select(d => d.Expected).ToArray()), ("actual", found.Select(d => d.Actual).ToArray()),
        ];
        await s.ExecuteAsync("""
            UPDATE inventory.reconciliation_findings f SET resolved_at = @at WHERE f.organization_id = @o AND f.resolved_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM unnest(@batches, @checks) AS n (batch_id, check_code) WHERE n.batch_id = f.batch_id AND n.check_code = f.check_code)
            """, parameters);
        await s.ExecuteAsync("""
            UPDATE inventory.reconciliation_findings f SET last_detected_at = @at, expected_value = n.expected, actual_value = n.actual
            FROM unnest(@batches, @checks, @expected, @actual) AS n (batch_id, check_code, expected, actual)
            WHERE f.organization_id = @o AND f.resolved_at IS NULL AND n.batch_id = f.batch_id AND n.check_code = f.check_code
            """, parameters);
        var inserted = (await s.QueryAsync("""
            INSERT INTO inventory.reconciliation_findings (id, organization_id, branch_id, batch_id, check_code, expected_value, actual_value, first_run_id, first_detected_at, last_detected_at)
            SELECT gen_random_uuid(), @o, n.branch_id, n.batch_id, n.check_code, n.expected, n.actual, @run, @at, @at
            FROM unnest(@branches, @batches, @checks, @expected, @actual) AS n (branch_id, batch_id, check_code, expected, actual)
            ON CONFLICT (batch_id, check_code) WHERE resolved_at IS NULL DO NOTHING RETURNING batch_id, check_code
            """, r => (r.GetGuid(0), r.GetString(1)), parameters)).ToHashSet();
        return [.. found.Where(d => inserted.Contains((d.BatchId, d.Check)))];
    }

    /// <summary>Null for users of all branches; the others see only what was found in their own branches.</summary>
    private static Guid[]? BranchesOf(Actor actor) => actor.AllBranches ? null : [.. actor.Branches.Select(b => b.Id)];

    /// <summary>The runs, with the numbers of findings in the branches of the user.</summary>
    public async Task<Result<Page<ReconciliationRun>>> ListAsync(Actor actor, int? page, int? pageSize, CancellationToken ct)
    {
        var paging = Paging.From(page, pageSize);
        if (!paging.IsSuccess)
        {
            return Result<Page<ReconciliationRun>>.Failure(paging.Error!);
        }

        await using var s = await db.OpenAsync(ct);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM inventory.reconciliation_runs WHERE organization_id = @o", ("o", actor.OrganizationId));
        return Result<Page<ReconciliationRun>>.Success(new Page<ReconciliationRun>(
            await s.QueryAsync("""
                SELECT r.id, r.business_date, r.run_at, r.requested_by, r.batches_checked,
                    CASE WHEN @branches::uuid[] IS NULL THEN r.open_findings ELSE f.open END AS open_findings, CASE WHEN @branches::uuid[] IS NULL THEN r.new_findings ELSE f.new END AS new_findings
                FROM (SELECT * FROM inventory.reconciliation_runs WHERE organization_id = @o ORDER BY run_at DESC, id DESC LIMIT @limit OFFSET @offset) r
                CROSS JOIN LATERAL (SELECT count(*)::integer AS open, (count(*) FILTER (WHERE first_run_id = r.id))::integer AS new FROM inventory.reconciliation_findings
                    WHERE organization_id = @o AND branch_id = ANY(@branches) AND first_detected_at <= r.run_at AND last_detected_at >= r.run_at) f
                ORDER BY r.run_at DESC, r.id DESC
                """, MapRun, ("o", actor.OrganizationId), ("branches", BranchesOf(actor)), ("limit", paging.Value!.Size), ("offset", paging.Value.Offset)), paging.Value.Number, paging.Value.Size, total));
    }

    /// <summary>The findings a run saw in the branches of the user, new and old, also when they were resolved later.</summary>
    public async Task<Result<IReadOnlyList<ReconciliationFinding>>> FindingsAsync(Actor actor, Guid runId, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        if (await s.FirstAsync("SELECT * FROM inventory.reconciliation_runs WHERE organization_id = @o AND id = @id", MapRun, ("o", actor.OrganizationId), ("id", runId)) is not { } run)
        {
            return Result<IReadOnlyList<ReconciliationFinding>>.Failure(InventoryErrors.NotFound);
        }

        return Result<IReadOnlyList<ReconciliationFinding>>.Success(await s.QueryAsync("""
            SELECT f.*, b.batch_number, b.medicine_id FROM inventory.reconciliation_findings f JOIN inventory.batches b ON b.id = f.batch_id
            WHERE f.organization_id = @o AND (@branches::uuid[] IS NULL OR f.branch_id = ANY(@branches)) AND f.first_detected_at <= @at AND f.last_detected_at >= @at ORDER BY f.first_detected_at, f.batch_id, f.check_code LIMIT 1000
            """, r => new ReconciliationFinding(r.Get<Guid>("id"), r.Get<Guid>("branch_id"), r.Get<Guid>("batch_id"), r.Get<string>("batch_number")!, r.Get<Guid>("medicine_id"), r.Get<string>("check_code")!,
            r.Get<string>("expected_value")!, r.Get<string>("actual_value")!, r.Get<Guid>("first_run_id"), r.Get<DateTimeOffset>("first_detected_at"), r.Get<DateTimeOffset?>("resolved_at")),
            ("o", actor.OrganizationId), ("branches", BranchesOf(actor)), ("at", run.RunAt.UtcDateTime)));
    }

    /// <summary>True when the nightly run of this date is done.</summary>
    internal async Task<bool> HasNightlyRunAsync(Guid organizationId, DateOnly businessDate, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await HasNightlyRunAsync(s, organizationId, businessDate);
    }

    private static Task<bool> HasNightlyRunAsync(DbSession s, Guid organizationId, DateOnly businessDate)
        => s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM inventory.reconciliation_runs WHERE organization_id = @o AND business_date = @d AND requested_by IS NULL)", ("o", organizationId), ("d", businessDate));

    private static ReconciliationRun MapRun(NpgsqlDataReader r) => new(r.Get<Guid>("id"), r.Get<DateOnly>("business_date"), r.Get<DateTimeOffset>("run_at"), r.Get<Guid?>("requested_by"),
        r.Get<int>("batches_checked"), r.Get<int>("open_findings"), r.Get<int>("new_findings"));
}
