using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Pharmacy.BuildingBlocks.Infrastructure.Jobs;

/// <summary>Wakes up every 30 seconds and lets the scheduler run whatever is due. One instance only (no job server).</summary>
public sealed partial class JobHostedService(JobScheduler scheduler, ILogger<JobHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick);
        do
        {
            try
            {
                await scheduler.RunDueJobsAsync(stoppingToken);
            }
#pragma warning disable CA1031 // For example the database is down for a moment: an unhandled exception here would stop the whole API.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                LogTickFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The background jobs could not run; trying again at the next tick")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);
}
