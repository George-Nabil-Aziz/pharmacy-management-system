using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.Modules.Platform.Infrastructure.Live;

/// <summary>One open page of a signed-in user.</summary>
internal sealed record LiveConnection(HubCallerContext Context, Guid OrganizationId, Guid UserId, Guid SessionId, IReadOnlySet<Guid> Branches)
{
    public static LiveConnection Of(HubCallerContext context, Actor actor)
        => new(context, actor.OrganizationId, actor.UserId, actor.SessionId, actor.Branches.Select(b => b.Id).ToHashSet());
}

/// <summary>Everybody who is connected now. One instance of the application, so the memory is enough (D-07).</summary>
public sealed class LiveConnections
{
    /// <summary>More open pages than anybody needs; a page without a connection asks every minute.</summary>
    private const int MostPerUser = 10;

    private readonly ConcurrentDictionary<string, LiveConnection> _connections = new(StringComparer.Ordinal);
    private readonly Lock _adding = new();

    internal IReadOnlyCollection<LiveConnection> All => [.. _connections.Values];

    public bool IsEmpty => _connections.IsEmpty;

    public int CountOf(Guid userId) => _connections.Values.Count(c => c.UserId == userId);

    internal bool TryAdd(LiveConnection connection)
    {
        lock (_adding)
        {
            return CountOf(connection.UserId) < MostPerUser && _connections.TryAdd(connection.Context.ConnectionId, connection);
        }
    }

    internal void Disconnect(Guid userId)
    {
        foreach (var connection in _connections.Values.Where(c => c.UserId == userId))
        {
            connection.Context.Abort();
        }
    }

    internal void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);
}
