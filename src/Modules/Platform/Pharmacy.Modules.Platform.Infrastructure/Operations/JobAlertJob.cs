using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.Modules.Platform.Infrastructure.Operations;

/// <summary>Tells the owners once when a job has failed three times in a row, and again only after it has worked in between (FR-10-053).</summary>
public sealed class JobAlertJob(Db db, IDomainEventPublisher events) : IBackgroundJob
{
    private const int Failures = 3;

    private sealed record FailingJob(string Name, string EventKey, int Failures, Guid LastFailure);

    public string Name => "platform.job-alerts";

    public TimeSpan Interval => TimeSpan.Zero; // every tick of the job host

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        List<FailingJob> failing;
        List<Guid> organizations;
        await using (var s = await db.OpenAsync(cancellationToken))
        {
            failing = await s.QueryAsync("""
                SELECT r.name, k.key, r.consecutive_failures, f.id FROM platform.job_runs r JOIN platform.job_failures f ON f.name = r.name AND f.started_at = r.last_started_at
                    CROSS JOIN LATERAL (SELECT r.name || ':' || extract(epoch FROM r.failing_since) AS key) k
                WHERE r.consecutive_failures >= @n AND NOT EXISTS (SELECT 1 FROM platform.notifications n WHERE n.type = 'BACKGROUND_JOB_FAILING' AND n.event_key = k.key)
                """, r => new FailingJob(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetGuid(3)), ("n", Failures));
            if (failing.Count == 0)
            {
                return;
            }

            organizations = await s.QueryAsync("SELECT id FROM org.organizations", r => r.GetGuid(0));
        }

        // The jobs belong to the server, so the owners of every organization on it are told.
        foreach (var organization in organizations)
        {
            await db.TransactAsync(async s =>
            {
                foreach (var job in failing)
                {
                    await events.PublishAsync(new NotificationRequested(s.Transaction!, organization, null, NotificationType.BackgroundJobFailing,
                        new Dictionary<string, object?> { ["jobName"] = job.Name, ["failureCount"] = job.Failures }, "BackgroundJob", job.LastFailure, EventKey: job.EventKey), s.Ct);
                }

                return Result.Success();
            }, cancellationToken);
        }
    }
}
