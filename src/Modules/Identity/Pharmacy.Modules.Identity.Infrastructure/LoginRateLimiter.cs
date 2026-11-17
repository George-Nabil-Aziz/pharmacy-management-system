using System.Collections.Concurrent;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Fixed one-minute windows for login attempts (US-01-07-AC8, SPEC-01): at most 30 per IP and 10 per IP + e-mail.
/// In-memory, which is correct for the single-instance first release (ADR-011); a shared store is needed only when
/// the API runs on several servers (DEFERRED-SCOPE D-07).
/// </summary>
public sealed class LoginRateLimiter(TimeProvider clock)
{
    public const int PerIpLimit = 30;
    public const int PerIpAndEmailLimit = 10;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<string, (DateTimeOffset Start, int Count)> _counters = new(StringComparer.Ordinal);

    /// <summary>Counts the attempt; returns how long to wait when a limit is exceeded, otherwise null.</summary>
    public TimeSpan? TryAcquire(string ipAddress, string normalizedEmail)
    {
        var now = clock.GetUtcNow();
        var ipWait = Hit($"ip:{ipAddress}", PerIpLimit, now);
        var pairWait = Hit($"pair:{ipAddress}|{normalizedEmail}", PerIpAndEmailLimit, now);
        Prune(now);
        return ipWait ?? pairWait;
    }

    private TimeSpan? Hit(string key, int limit, DateTimeOffset now)
    {
        var entry = _counters.AddOrUpdate(
            key,
            _ => (now, 1),
            (_, current) => now - current.Start >= Window ? (now, 1) : (current.Start, current.Count + 1));
        return entry.Count > limit ? entry.Start + Window - now : null;
    }

    private void Prune(DateTimeOffset now)
    {
        if (_counters.Count < 10_000)
        {
            return;
        }

        foreach (var (key, value) in _counters)
        {
            if (now - value.Start >= Window)
            {
                _counters.TryRemove(key, out _);
            }
        }
    }
}
