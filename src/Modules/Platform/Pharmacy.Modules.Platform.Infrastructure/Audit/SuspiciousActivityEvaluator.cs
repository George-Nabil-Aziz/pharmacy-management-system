using System.Globalization;
using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <summary>
/// Evaluates one business date (US-10-07, FR-10-017). Doing it again gives the same findings, only corrects them when an entry came late, and
/// tells the owners once.
/// </summary>
public sealed class SuspiciousActivityEvaluator(Db db, ISignInHistory signIns, IUserDirectory users, IBranchDirectory branches, ISettingsReader settings, IDomainEventPublisher events, TimeProvider clock)
{
    private const string Voided = "SALES.SALE_VOIDED";
    private const string Discounted = "SALES.DISCOUNT_OVERRIDE_APPROVED";

    /// <param name="Cashier">Who sold the voided sale, or asked for the discount.</param>
    private sealed record Entry(Guid BranchId, string Action, FindingSource Source, Guid? Cashier, Guid? Approver);

    private sealed record Found(Guid? BranchId, SuspiciousFinding Finding);

    public async Task EvaluateAsync(Guid organizationId, DateOnly date, CancellationToken ct)
    {
        // Wide enough for every time zone; each branch then takes its own day.
        var (from, until) = (new DateTimeOffset(date.AddDays(-1), default, TimeSpan.Zero), new DateTimeOffset(date.AddDays(2), default, TimeSpan.Zero));
        var all = await branches.ListAsync(organizationId, ct);
        var (voids, discounts) = (await settings.GetAsync(PharmacySettings.SuspiciousVoidsPerCashierPerDay, organizationId, null, ct), await settings.GetAsync(PharmacySettings.SuspiciousDiscountOverridesPerDay, organizationId, null, ct));
        var found = new List<Found>();

        var entries = await EntriesAsync(organizationId, from, until, ct);
        foreach (var branch in all)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(branch.TimeZone);
            var own = entries.FindAll(e => e.BranchId == branch.Id && SuspiciousActivity.DateOf(e.Source.At, zone) == date);
            IEnumerable<UserAct> Acts(string action, Func<Entry, Guid?> who) => own.Where(e => e.Action == action && who(e) is not null).Select(e => new UserAct(who(e)!.Value, e.Source));
            found.AddRange(SuspiciousActivity.MoreThan(SuspiciousRule.Voids, voids, Acts(Voided, e => e.Cashier))
                .Concat(SuspiciousActivity.MoreThan(SuspiciousRule.DiscountsAsked, discounts, Acts(Discounted, e => e.Cashier)))
                .Concat(SuspiciousActivity.MoreThan(SuspiciousRule.DiscountsApproved, discounts, Acts(Discounted, e => e.Approver)))
                .Select(f => new Found(branch.Id, f)));
        }

        // A sign-in names no branch. It counts for the only branch of the user, and otherwise with the hours of the organization.
        var attempts = await signIns.ListAsync(organizationId, from, until, ct);
        var branchOf = (await users.ListAsync(organizationId, null, ct)).ToDictionary(u => u.Id, u => all.Count == 1 ? all[0].Id : !u.AllBranches && u.BranchIds.Count == 1 ? u.BranchIds.Single() : (Guid?)null);
        foreach (var group in attempts.GroupBy(a => branchOf.GetValueOrDefault(a.UserId)))
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(all.FirstOrDefault(b => b.Id == group.Key)?.TimeZone ?? all[0].TimeZone);
            var hours = new AfterHours(Time(await settings.GetAsync(PharmacySettings.AuditAfterHoursStart, organizationId, group.Key, ct)), Time(await settings.GetAsync(PharmacySettings.AuditAfterHoursEnd, organizationId, group.Key, ct)));
            IEnumerable<UserAct> Acts(bool succeeded) => group.Where(a => a.Succeeded == succeeded).Select(a => new UserAct(a.UserId, new FindingSource(a.Id, a.At)));
            found.AddRange(SuspiciousActivity.SignInsAfterHours(date, zone, hours, Acts(true)).Concat(SuspiciousActivity.FailedSignIns(date, zone, Acts(false))).Select(f => new Found(group.Key, f)));
        }

        await StoreAsync(organizationId, date, found, ct);
    }

    private static TimeOnly Time(string value) => TimeOnly.ParseExact(value, "HH:mm", CultureInfo.InvariantCulture);

    private async Task<List<Entry>> EntriesAsync(Guid organizationId, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        // An older entry of a void does not name the cashier of the sale; whoever voided it is then the best answer.
        return await s.QueryAsync("""
            SELECT id, occurred_at, branch_id, action, COALESCE(after_json ->> 'cashierId', after_json ->> 'requestedBy', actor_user_id::text)::uuid, (after_json ->> 'approvedBy')::uuid
            FROM platform.audit_logs WHERE organization_id = @o AND occurred_at >= @from AND occurred_at < @until AND action = ANY(@actions) AND branch_id IS NOT NULL
            """, r => new Entry(r.GetGuid(2), r.GetString(3), new FindingSource(r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1)), r.IsDBNull(4) ? null : r.GetGuid(4), r.IsDBNull(5) ? null : r.GetGuid(5)),
            ("o", organizationId), ("from", from), ("until", until), ("actions", new[] { Voided, Discounted }));
    }

    private Task<Result> StoreAsync(Guid organizationId, DateOnly date, List<Found> found, CancellationToken ct) => db.TransactAsync(async s =>
    {
        var now = clock.GetUtcNow();
        var run = await s.ScalarAsync<Guid>("""
            INSERT INTO platform.suspicious_activity_runs (id, organization_id, business_date, evaluated_at) VALUES (@id, @o, @date, @now)
            ON CONFLICT (organization_id, business_date) DO UPDATE SET evaluated_at = @now RETURNING id
            """, ("id", Guid.CreateVersion7()), ("o", organizationId), ("date", date), ("now", now));
        foreach (var (branch, f) in found)
        {
            await s.ExecuteAsync("""
                INSERT INTO platform.suspicious_activity_findings (id, organization_id, run_id, rule, branch_id, user_id, event_count, threshold, sources, found_at)
                VALUES (@id, @o, @run, @rule, @b, @u, @count, @threshold, @sources::jsonb, @now)
                ON CONFLICT ON CONSTRAINT uq_suspicious_activity_findings DO UPDATE SET event_count = EXCLUDED.event_count, threshold = EXCLUDED.threshold, sources = EXCLUDED.sources
                """, ("id", Guid.CreateVersion7()), ("o", organizationId), ("run", run), ("rule", f.Rule), ("b", branch), ("u", f.UserId), ("count", f.Sources.Count), ("threshold", f.Threshold),
                ("sources", JsonSerializer.Serialize(f.Sources, JsonSerializerOptions.Web)), ("now", now));
        }

        if (found.Count > 0)
        {
            await events.PublishAsync(new NotificationRequested(s.Transaction!, organizationId, null, NotificationType.SuspiciousActivityDetected,
                new Dictionary<string, object?> { ["findingCount"] = found.Count, ["businessDate"] = date }, "SuspiciousActivityRun", run, EventKey: date.ToString("O", CultureInfo.InvariantCulture)), s.Ct);
        }

        return Result.Success();
    }, ct);
}
