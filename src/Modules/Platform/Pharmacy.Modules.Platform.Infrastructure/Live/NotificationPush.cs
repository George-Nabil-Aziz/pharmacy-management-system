using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pharmacy.Modules.Platform.Infrastructure.Notifications;

namespace Pharmacy.Modules.Platform.Infrastructure.Live;

/// <summary>
/// Sends what was committed to the open pages of its recipients (US-10-12, FR-10-030). The requests only put a note into a queue; this reads
/// the notification again from the database, so nothing that was rolled back can get out. A message that is lost does no harm: every
/// page also reads the list when it connects, and from time to time.
/// </summary>
/// <param name="services">Asked for the database only when there is something to send: the application starts and answers without one.</param>
public sealed partial class NotificationPush(LiveConnections connections, IHubContext<NotificationHub> hub, IServiceProvider services, ILogger<NotificationPush> logger) : BackgroundService
{
    private static readonly TimeSpan LongestSend = TimeSpan.FromSeconds(5);

    private readonly Channel<Func<CancellationToken, Task>> _queue = Channel.CreateBounded<Func<CancellationToken, Task>>(new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    private NotificationReader Reader => services.GetRequiredService<NotificationReader>();

    /// <summary>Call it after the commit. It returns at once and never fails.</summary>
    public void Created(Guid organizationId, Guid notificationId)
        => Enqueue(async ct =>
        {
            foreach (var (userId, item) in (await Reader.OfNotificationAsync(organizationId, notificationId, ct)).Where(r => connections.CountOf(r.UserId) > 0))
            {
                try
                {
                    await SendAsync(userId, "notificationCreated", item, ct);
                    await SendAsync(userId, "unreadCountChanged", await Reader.CountUnreadAsync(organizationId, userId, ct), ct);
                }
                catch (TimeoutException ex)
                {
                    LogFailed(logger, ex); // and on with the next recipient
                }
            }
        });

    /// <param name="notificationId">Null: many at once.</param>
    public void StatusChanged(Guid organizationId, Guid userId, Guid? notificationId, string status)
        => Enqueue(async ct =>
        {
            if (connections.CountOf(userId) > 0)
            {
                await SendAsync(userId, "notificationStatusChanged", new { id = notificationId, status }, ct);
                await SendAsync(userId, "unreadCountChanged", await Reader.CountUnreadAsync(organizationId, userId, ct), ct);
            }
        });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var send in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await send(stoppingToken);
            }
#pragma warning disable CA1031 // One message that cannot be sent must not stop the others.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                LogFailed(logger, ex);
            }
        }
    }

    private void Enqueue(Func<CancellationToken, Task> send)
    {
        if (!connections.IsEmpty)
        {
            _queue.Writer.TryWrite(send);
        }
    }

    /// <summary>All messages go through one queue, so a page that never reads must not hold up the others: its user is disconnected, and whoever is still there connects again.</summary>
    private async Task SendAsync(Guid userId, string message, object payload, CancellationToken ct)
    {
        try
        {
            await hub.Clients.Group(NotificationHub.UserGroup(userId)).SendAsync(message, payload, ct).WaitAsync(LongestSend, ct);
        }
        catch (TimeoutException)
        {
            connections.Disconnect(userId);
            throw;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A notification could not be sent to the open pages; they read it themselves")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
