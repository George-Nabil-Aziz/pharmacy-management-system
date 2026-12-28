using System.Net;
using System.Threading.Channels;

namespace Pharmacy.BuildingBlocks.Application;

/// <summary>One request that may have changed something. It has no body, no query and no ids of the address (US-10-06).</summary>
public sealed record ActionLogEntry(
    Guid Id, DateTimeOffset OccurredAt, Guid OrganizationId, Guid? BranchId, Guid UserId, string Method, string RouteTemplate, int StatusCode, int DurationMs,
    string CorrelationId, IPAddress? IpAddress, string? UserAgent);

/// <summary>
/// Entries on their way to the database. A request only puts its entry here, so it is neither slower nor able to fail because of the log.
/// When the database cannot keep up, entries are dropped and counted instead of filling the memory.
/// </summary>
public sealed class ActionLogBuffer
{
    private const int Capacity = 20_000;

    private readonly Channel<ActionLogEntry> _entries = Channel.CreateBounded<ActionLogEntry>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
    private long _dropped;

    /// <summary>Never waits.</summary>
    public void Add(ActionLogEntry entry)
    {
        if (!_entries.Writer.TryWrite(entry))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    public bool IsEmpty => _entries.Reader.Count == 0;

    public List<ActionLogEntry> Take(int most)
    {
        var batch = new List<ActionLogEntry>();
        while (batch.Count < most && _entries.Reader.TryRead(out var entry))
        {
            batch.Add(entry);
        }

        return batch;
    }

    /// <summary>How many entries were lost since the last call.</summary>
    public long TakeDropped() => Interlocked.Exchange(ref _dropped, 0);
}
