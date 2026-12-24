using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

/// <summary>Deletes notifications older than 90 days with their recipient records, in small batches (FR-10-024).</summary>
public sealed class NotificationPurgeJob(Db db, TimeProvider clock) : IBackgroundJob
{
    private const int BatchSize = 5000;

    public string Name => "platform.notification-purge";

    public TimeSpan Interval => TimeSpan.FromDays(1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var s = await db.OpenAsync(cancellationToken);
        while (await s.ExecuteAsync("DELETE FROM platform.notifications WHERE id IN (SELECT id FROM platform.notifications WHERE created_at < @t LIMIT @n)", ("t", now.AddDays(-90)), ("n", BatchSize)) == BatchSize)
        {
        }

        await s.ExecuteAsync("DELETE FROM platform.notification_dedup WHERE last_created_at < @t", ("t", now.AddDays(-1)));
    }
}
