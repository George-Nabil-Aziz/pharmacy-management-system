using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Deletes login attempts after their retention time, and refresh tokens 30 days after the last moment their session could
/// have been renewed (NFR-01-013), and failure counters of addresses that no longer count. Sessions stay: they hold no secret and show who was signed in.
/// </summary>
public sealed class SignInCleanupJob(Db db, TimeProvider clock, TimeSpan loginAttemptRetention) : IBackgroundJob
{
    private const int BatchSize = 5000;
    private static readonly TimeSpan TokenRetention = TimeSpan.FromDays(30);

    public string Name => "identity.sign-in-cleanup";

    public TimeSpan Interval => TimeSpan.FromDays(1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        await using var s = await db.OpenAsync(cancellationToken);
        await DeleteAsync(s, "DELETE FROM identity.login_attempts WHERE id IN (SELECT id FROM identity.login_attempts WHERE occurred_at < @t LIMIT @n)", now - loginAttemptRetention);
        await DeleteAsync(s, """
            DELETE FROM identity.refresh_tokens WHERE id IN (
                SELECT t.id FROM identity.refresh_tokens t JOIN identity.sessions s ON s.id = t.session_id WHERE s.created_at < @t LIMIT @n)
            """, now - AuthService.RefreshAbsoluteLifetime - TokenRetention);

        await DeleteAsync(s, "DELETE FROM identity.mfa_challenges WHERE id IN (SELECT id FROM identity.mfa_challenges WHERE expires_at < @t LIMIT @n)", now.AddDays(-1));

        // A counter has no time limit (FR-01-016), so failures are forgotten only when the attempts themselves are. A sign-in at the same
        // moment changes the counter, and then its row stays.
        await DeleteAsync(s, """
            DELETE FROM identity.login_locks l USING (
                SELECT email_hash, failed_count FROM identity.login_locks c
                WHERE (locked_until IS NULL OR locked_until <= @t) AND (failed_count = 0 OR NOT EXISTS (SELECT 1 FROM identity.login_attempts a WHERE a.email_hash = c.email_hash)) LIMIT @n) c
            WHERE l.email_hash = c.email_hash AND l.failed_count = c.failed_count AND (l.locked_until IS NULL OR l.locked_until <= @t)
            """, now);
    }

    private static async Task DeleteAsync(DbSession s, string sql, DateTimeOffset before)
    {
        while (await s.ExecuteAsync(sql, ("t", before), ("n", BatchSize)) == BatchSize)
        {
        }
    }
}
