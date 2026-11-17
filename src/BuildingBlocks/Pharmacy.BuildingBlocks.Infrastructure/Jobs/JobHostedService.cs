using Microsoft.Extensions.Hosting;

namespace Pharmacy.BuildingBlocks.Infrastructure.Jobs;

/// <summary>Wakes up every 30 seconds and lets the scheduler run whatever is due. One instance only (no job server).</summary>
public sealed class JobHostedService(JobScheduler scheduler) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick);
        do
        {
            await scheduler.RunDueJobsAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
