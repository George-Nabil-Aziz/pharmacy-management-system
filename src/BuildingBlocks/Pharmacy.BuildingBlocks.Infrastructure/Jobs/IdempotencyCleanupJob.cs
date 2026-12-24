using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.BuildingBlocks.Infrastructure.Jobs;

/// <summary>Removes idempotency records older than 24 hours (API-DESIGN §9).</summary>
public sealed class IdempotencyCleanupJob(Db db, TimeProvider clock) : IBackgroundJob
{
    public string Name => "platform.idempotency-cleanup";

    public TimeSpan Interval => TimeSpan.FromHours(1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        await s.ExecuteAsync("DELETE FROM platform.idempotency_records WHERE created_at < @t", ("t", clock.GetUtcNow().AddHours(-24)));
    }
}
