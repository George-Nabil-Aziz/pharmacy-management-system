using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Deletes login attempts after their retention time, and refresh tokens 30 days after the last moment their session could
/// have been renewed (NFR-01-013). Sessions stay: they hold no secret and show who was signed in.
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
    }

    private static async Task DeleteAsync(DbSession s, string sql, DateTimeOffset before)
    {
        while (await s.ExecuteAsync(sql, ("t", before), ("n", BatchSize)) == BatchSize)
        {
        }
    }
}
