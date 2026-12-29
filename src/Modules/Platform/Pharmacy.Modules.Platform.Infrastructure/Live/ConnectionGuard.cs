using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.Modules.Platform.Infrastructure.Notifications;

namespace Pharmacy.Modules.Platform.Infrastructure.Live;

/// <summary>
/// Every other request is checked when it comes; an open line is not, so this looks again (FR-10-029, BR-G-30). It hangs up when the user
/// was deactivated, the session has ended, the permission is gone, or the branches are others than at the start. A page that may
/// still connect does so at once, and gets the groups of now.
/// </summary>
/// <param name="services">Asked for what needs the database only when somebody is connected: the application starts and answers without one.</param>
public sealed partial class ConnectionGuard(LiveConnections connections, IServiceProvider services, ILogger<ConnectionGuard> logger) : BackgroundService
{
    /// <summary>With the time of one round this stays well below the 60 seconds of the requirement.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await CheckAsync(stoppingToken);
        }
    }

    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        foreach (var session in connections.All.GroupBy(c => (c.UserId, c.SessionId)))
        {
            try
            {
                var actor = await services.GetRequiredService<IActorLoader>().LoadAsync(session.Key.UserId, session.Key.SessionId, cancellationToken);
                var branches = actor is { MustChangePassword: false, MfaEnrollmentRequired: false } && actor.Can(NotificationRules.ReadPermission) ? actor.Branches.Select(b => b.Id).ToHashSet() : null;
                foreach (var connection in session.Where(c => branches is null || !branches.SetEquals(c.Branches)))
                {
                    connection.Context.Abort(); // also takes it out of its groups
                }
            }
#pragma warning disable CA1031 // For example the database is down for a moment: the next round looks again.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "An open connection could not be checked; trying again in the next round")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
