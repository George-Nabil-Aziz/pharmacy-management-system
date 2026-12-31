using System.Collections.Concurrent;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>At most <paramref name="Limit"/> attempts with the same <paramref name="Key"/> in one <paramref name="Window"/>.</summary>
public readonly record struct AttemptLimit(string Key, int Limit, TimeSpan Window);

/// <summary>
/// Fixed-window counters for endpoints that can be attacked by guessing (FR-01-018). In-memory, which is correct for the
/// single-instance first release (ADR-011); a shared store is needed only when the API runs on several servers
/// (DEFERRED-SCOPE D-07).
/// </summary>
public sealed class AttemptLimiter(TimeProvider clock)
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, (DateTimeOffset End, int Count)> _counters = new(StringComparer.Ordinal);

    /// <summary>Login: 30 per minute per IP and 10 per minute per IP + e-mail (US-01-07-AC8).</summary>
    public TimeSpan? Login(string ip, string normalizedEmail)
        => TryAcquire(new($"login-ip:{ip}", 30, Minute), new($"login:{ip}|{normalizedEmail}", 10, Minute));

    /// <summary>The second step of the sign-in: 30 per minute per IP, counted apart from the passwords. Five wrong codes end the attempt anyway.</summary>
    public TimeSpan? LoginCode(string ip) => TryAcquire(new AttemptLimit($"login-code:{ip}", 30, Minute));

    /// <summary>The first code of an enrollment: 10 in 15 minutes per user, because whoever guesses it gets the recovery codes.</summary>
    public TimeSpan? EnrollmentCode(Guid userId) => TryAcquire(new AttemptLimit($"enrollment-code:{userId}", 10, TimeSpan.FromMinutes(15)));

    /// <summary>Forgot password: 3 per hour per e-mail and 10 per hour per IP (US-01-06-AC6).</summary>
    public TimeSpan? ForgotPassword(string ip, string normalizedEmail)
        => TryAcquire(new($"forgot-ip:{ip}", 10, Hour), new($"forgot:{normalizedEmail}", 3, Hour));

    /// <summary>The link that confirms the own address: 3 per hour.</summary>
    public TimeSpan? ConfirmationLink(Guid userId) => TryAcquire(new AttemptLimit($"confirm-email:{userId}", 3, Hour));

    /// <summary>Using a token from an e-mail: 10 per hour per IP.</summary>
    public TimeSpan? RedeemToken(string ip) => TryAcquire(new AttemptLimit($"redeem:{ip}", 10, Hour));

    /// <summary>Renewing the session: 30 per minute per IP (API-DESIGN §10).</summary>
    public TimeSpan? Refresh(string ip) => TryAcquire(new AttemptLimit($"refresh:{ip}", 30, Minute));

    /// <summary>All requests of a signed-in user together.</summary>
    public TimeSpan? Request(string userId, int perMinute) => TryAcquire(new AttemptLimit($"user:{userId}", perMinute, Minute));

    /// <summary>Refused manager overrides: 5 in 5 minutes per requesting user (SPEC-06 §12, US-06-07-AC5).</summary>
    public static AttemptLimit DeniedOverrides(Guid requesterId) => new($"override:{requesterId}", 5, TimeSpan.FromMinutes(5));

    /// <summary>Takes back an attempt that turned out not to count.</summary>
    public void Release(AttemptLimit limit)
        => _counters.AddOrUpdate(limit.Key, _ => (clock.GetUtcNow(), 0), (_, current) => (current.End, current.Count - 1));

    /// <summary>Counts the attempt against every limit; returns how long to wait when one is exceeded, otherwise null.</summary>
    public TimeSpan? TryAcquire(params ReadOnlySpan<AttemptLimit> limits)
    {
        var now = clock.GetUtcNow();
        TimeSpan? wait = null;
        foreach (var limit in limits)
        {
            var entry = _counters.AddOrUpdate(limit.Key, _ => (now + limit.Window, 1),
                (_, current) => current.End <= now ? (now + limit.Window, 1) : (current.End, current.Count + 1));
            if (entry.Count > limit.Limit && (wait is null || entry.End - now > wait))
            {
                wait = entry.End - now;
            }
        }

        Prune(now);
        return wait;
    }

    private void Prune(DateTimeOffset now)
    {
        if (_counters.Count < 10_000)
        {
            return;
        }

        foreach (var (key, value) in _counters)
        {
            if (value.End <= now)
            {
                _counters.TryRemove(key, out _);
            }
        }
    }
}
