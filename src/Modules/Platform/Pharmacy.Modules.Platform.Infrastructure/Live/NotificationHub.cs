using Microsoft.AspNetCore.SignalR;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Platform.Infrastructure.Live;

/// <summary>
/// The open line to the pages of a user (US-10-12, FR-10-029). The same middleware as for every other endpoint has checked the
/// session and the permission. There is nothing a client can call: the server alone decides about the groups.
/// </summary>
public sealed class NotificationHub(LiveConnections connections) : Hub
{
    public const string Path = "/hubs/notifications";

    public static string OrganizationGroup(Guid id) => $"org:{id}";

    public static string BranchGroup(Guid id) => $"branch:{id}";

    public static string UserGroup(Guid id) => $"user:{id}";

    public override async Task OnConnectedAsync()
    {
        var actor = Context.GetHttpContext()!.Actor();
        var connection = LiveConnection.Of(Context, actor);
        if (!connections.TryAdd(connection))
        {
            Context.Abort();
            return;
        }

        foreach (var group in connection.Branches.Select(BranchGroup).Append(OrganizationGroup(actor.OrganizationId)).Append(UserGroup(actor.UserId)))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, group);
        }

        // Only now nothing is missed any more, so the page reads the list after this and not after the greeting of the protocol.
        await Clients.Caller.SendAsync("ready", new { });
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Remove(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
