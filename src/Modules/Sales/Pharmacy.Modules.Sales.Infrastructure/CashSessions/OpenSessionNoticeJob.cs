using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <summary>
/// Tells the managers once a day about every cash session that has been open for more than 24 hours. It is not closed by
/// itself (SPEC-06 §13 case 24, OD-06-12). The de-duplication key of the notification makes it once a day.
/// </summary>
public sealed class OpenSessionNoticeJob(Db db, TimeProvider clock, IDomainEventPublisher events) : IBackgroundJob
{
    private sealed record OpenSession(Guid Id, Guid OrganizationId, Guid BranchId, string UserName, DateOnly OpenedOn);

    public string Name => "sales.open-session-notice";

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        List<OpenSession> sessions;
        await using (var s = await db.OpenAsync(cancellationToken))
        {
            sessions = await s.QueryAsync("SELECT id, organization_id, branch_id, user_name, opening_business_date FROM sales.cash_sessions WHERE status = 'Open' AND opened_at < @before ORDER BY opened_at",
                r => new OpenSession(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.GetFieldValue<DateOnly>(4)), ("before", clock.GetUtcNow().AddHours(-24)));
        }

        foreach (var session in sessions)
        {
            await db.TransactAsync(async s =>
            {
                await events.PublishAsync(new NotificationRequested(s.Transaction!, session.OrganizationId, session.BranchId, NotificationType.CashSessionStillOpen,
                    new Dictionary<string, object?> { ["cashierName"] = session.UserName, ["businessDate"] = session.OpenedOn }, "CashSession", session.Id, $"CASH_SESSION_STILL_OPEN:{session.Id}"), s.Ct);
                return Result.Success();
            }, cancellationToken);
        }
    }
}
