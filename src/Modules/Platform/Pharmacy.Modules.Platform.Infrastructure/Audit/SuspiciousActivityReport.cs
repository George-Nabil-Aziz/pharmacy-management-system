using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Audit;

/// <param name="Rule">One of <see cref="SuspiciousRule"/>.</param>
/// <param name="BranchId">Null for a sign-in of somebody with several branches.</param>
/// <param name="AuditLogIds">The entries of the audit log; empty for sign-ins, which are in the sign-in history of the user.</param>
/// <param name="Times">When each of the events was.</param>
public sealed record SuspiciousItem(
    Guid Id, DateOnly BusinessDate, string Rule, Guid? BranchId, Guid UserId, string? UserName, int Count, int? Threshold, IReadOnlyList<Guid> AuditLogIds, IReadOnlyList<DateTimeOffset> Times);

/// <param name="EvaluatedUntil">The last date that was evaluated; null before the first night.</param>
public sealed record SuspiciousReport(DateOnly From, DateOnly To, DateOnly? EvaluatedUntil, IReadOnlyList<SuspiciousItem> Items);

/// <summary>What the daily evaluations found, newest date first (US-10-07). Users without all branches see only what belongs to theirs.</summary>
public sealed class SuspiciousActivityReport(Db db, IUserDirectory users)
{
    private const int MostDays = 31;
    private static readonly Error InvalidRange = new("AUDIT.INVALID_DATE_RANGE", "Choose a date, or a start and an end date at most 31 days apart.", ErrorKind.Validation);

    /// <param name="date">One date, instead of <paramref name="from"/> and <paramref name="to"/>.</param>
    public async Task<Result<SuspiciousReport>> ReadAsync(Actor actor, DateOnly? date, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if ((date ?? from) is not { } first || (date ?? to) is not { } last || (date is not null && (from ?? to) is not null) || first > last || last.DayNumber - first.DayNumber >= MostDays)
        {
            return Result<SuspiciousReport>.Failure(InvalidRange);
        }

        var names = (await users.ListAsync(actor.OrganizationId, null, cancellationToken)).ToDictionary(u => u.Id, u => u.FullName);
        await using var s = await db.OpenAsync(cancellationToken);
        var items = await s.QueryAsync("""
            SELECT f.id, r.business_date, f.rule, f.branch_id, f.user_id, f.event_count, f.threshold, f.sources::text
            FROM platform.suspicious_activity_findings f JOIN platform.suspicious_activity_runs r ON r.organization_id = f.organization_id AND r.id = f.run_id
            WHERE f.organization_id = @o AND r.business_date BETWEEN @from AND @to AND (@all OR f.branch_id = ANY(@branches)) ORDER BY r.business_date DESC, f.event_count DESC, f.id
            """, r =>
        {
            var sources = JsonSerializer.Deserialize<List<FindingSource>>(r.GetString(7), JsonSerializerOptions.Web)!;
            var (rule, user) = (r.GetString(2), r.GetGuid(4));
            return new SuspiciousItem(r.GetGuid(0), r.GetFieldValue<DateOnly>(1), rule, r.IsDBNull(3) ? null : r.GetGuid(3), user, names.GetValueOrDefault(user), r.GetInt32(5), r.IsDBNull(6) ? null : r.GetInt32(6),
                rule is SuspiciousRule.AfterHours or SuspiciousRule.FailedLogins ? [] : [.. sources.Select(x => x.Id)], [.. sources.Select(x => x.At)]);
        }, ("o", actor.OrganizationId), ("from", first), ("to", last), ("all", actor.AllBranches), ("branches", actor.Branches.Select(b => b.Id).ToArray()));
        return Result<SuspiciousReport>.Success(new SuspiciousReport(first, last,
            await s.ScalarAsync<DateOnly?>("SELECT max(business_date) FROM platform.suspicious_activity_runs WHERE organization_id = @o", ("o", actor.OrganizationId)), items));
    }
}
