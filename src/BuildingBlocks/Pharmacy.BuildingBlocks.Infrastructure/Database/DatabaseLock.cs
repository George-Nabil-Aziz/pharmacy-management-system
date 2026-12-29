namespace Pharmacy.BuildingBlocks.Infrastructure.Database;

/// <summary>
/// Lets only one run do a piece of work, also when two processes overlap. It is an advisory lock of PostgreSQL, so it ends with the
/// connection: after a crash nothing stays locked.
/// </summary>
public sealed class DatabaseLock : IAsyncDisposable
{
    private const string Key = "hashtextextended(@name, 0)";
    private readonly DbSession _session;
    private readonly string _name;

    private DatabaseLock(DbSession session, string name) => (_session, _name) = (session, name);

    /// <summary>Null when somebody else holds it.</summary>
    public static async Task<DatabaseLock?> TryAsync(Db db, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var session = await db.OpenAsync(cancellationToken);
        if (await session.ScalarAsync<bool>($"SELECT pg_try_advisory_lock({Key})", ("name", name)))
        {
            return new DatabaseLock(session, name);
        }

        await session.DisposeAsync();
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            // Not with the token of the work: it may be cancelled, and the connection goes back to the pool.
            await new DbSession(_session.Connection, null, ownsConnection: false, CancellationToken.None).ExecuteAsync($"SELECT pg_advisory_unlock({Key})", ("name", _name));
        }
        finally
        {
            await _session.DisposeAsync();
        }
    }
}
