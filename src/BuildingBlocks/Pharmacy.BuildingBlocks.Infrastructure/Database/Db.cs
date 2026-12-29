using System.Data.Common;
using System.Globalization;
using System.Runtime.CompilerServices;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Infrastructure.Database;

/// <summary>Opens database sessions. One instance per application.</summary>
public sealed class Db(string connectionString)
{
    private const int MaxAttempts = 3;

    private static readonly AsyncLocal<TimeSpan?> QueryTime = new();

    /// <summary>
    /// Gives every query more time than the 30 seconds of Npgsql until the result is disposed, for work in the background that nobody
    /// waits for. It counts for everything this operation calls, also in other modules, and for nothing else at the same time.
    /// </summary>
    public static IDisposable AllowSlowQueries(TimeSpan time)
    {
        var before = QueryTime.Value;
        QueryTime.Value = time;
        return new SlowQueries(before);
    }

    /// <summary>Seconds; null for the default of the connection.</summary>
    internal static int? CommandTimeout => (int?)QueryTime.Value?.TotalSeconds;

    private sealed class SlowQueries(TimeSpan? before) : IDisposable
    {
        public void Dispose() => QueryTime.Value = before;
    }

    /// <summary>
    /// PostgreSQL accepts 100 connections unless it is configured otherwise, and Npgsql would take all of them. In a rush a request then
    /// waits for a free one instead of failing with "too many clients", and backups and maintenance can still connect.
    /// </summary>
    private const int MaxConnections = 80;

    public string ConnectionString { get; } = Limited(connectionString);

    private static string Limited(string connectionString)
    {
        var settings = new NpgsqlConnectionStringBuilder(connectionString);
        if (settings.MaxPoolSize <= MaxConnections)
        {
            return connectionString;
        }

        settings.MaxPoolSize = MaxConnections;
        return settings.ConnectionString;
    }

    /// <summary>A session without a transaction, for queries.</summary>
    public async Task<DbSession> OpenAsync(CancellationToken cancellationToken = default)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            return new DbSession(connection, null, ownsConnection: true, cancellationToken);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Runs one business operation in a transaction: commits when it returns success, rolls everything back when it
    /// returns a failure or throws (BR-G-19), unless it asked for <see cref="DbSession.CommitFailure"/>. Lock waits are limited to 3 seconds. After a deadlock the whole operation runs
    /// again, at most twice (DATABASE-DESIGN §8.4), so it must have no effect outside its session.
    /// </summary>
    public async Task<Result<T>> TransactAsync<T>(Func<DbSession, Task<Result<T>>> operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await RunAsync(operation, cancellationToken);
            }
            catch (PostgresException ex) when (attempt < MaxAttempts && ex.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure)
            {
                await Task.Delay(Random.Shared.Next(50, 200), cancellationToken);
            }
        }
    }

    private async Task<Result<T>> RunAsync<T>(Func<DbSession, Task<Result<T>>> operation, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var session = new DbSession(connection, transaction, ownsConnection: false, cancellationToken);
        session.TakeAfterCommit(); // Npgsql uses the object of a transaction again
        await session.ExecuteAsync("SET LOCAL lock_timeout = '3s'");
        var result = await operation(session);
        if (result.IsSuccess || session.CommitsFailure)
        {
            await transaction.CommitAsync(cancellationToken);
            foreach (var action in session.TakeAfterCommit())
            {
                action();
            }
        }

        return result;
    }

    public async Task<Result> TransactAsync(Func<DbSession, Task<Result>> operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var result = await TransactAsync<bool>(async s =>
        {
            var inner = await operation(s);
            return inner.IsSuccess ? Result<bool>.Success(true) : Result<bool>.Failure(inner.Error!);
        }, cancellationToken);
        return result.IsSuccess ? Result.Success() : Result.Failure(result.Error!);
    }
}

/// <summary>One statement with its values, for <see cref="DbSession.ExecuteManyAsync"/>.</summary>
public readonly record struct SqlStatement(string Sql, params (string Name, object? Value)[] Parameters);

/// <summary>
/// A connection with its optional transaction and short helpers for parameterized SQL. SQL text must be a constant or
/// built from constants; every value is passed as a parameter.
/// </summary>
public sealed class DbSession : IAsyncDisposable
{
    private static readonly ConditionalWeakTable<NpgsqlTransaction, List<Action>> ActionsAfterCommit = [];
    private readonly bool _ownsConnection;

    public DbSession(NpgsqlConnection connection, NpgsqlTransaction? transaction, bool ownsConnection, CancellationToken cancellationToken)
    {
        Connection = connection;
        Transaction = transaction;
        _ownsConnection = ownsConnection;
        Ct = cancellationToken;
    }

    public NpgsqlConnection Connection { get; }

    public NpgsqlTransaction? Transaction { get; }

    public CancellationToken Ct { get; }

    internal bool CommitsFailure { get; private set; }

    /// <summary>Joins the transaction another module opened; the caller keeps control of commit and rollback.</summary>
    public static DbSession Join(DbTransaction transaction, CancellationToken cancellationToken)
    {
        var npgsql = (NpgsqlTransaction)transaction;
        return new DbSession(npgsql.Connection!, npgsql, ownsConnection: false, cancellationToken);
    }

    /// <summary>
    /// Commits what was written although the operation returns a failure: for a refusal that has to be recorded. The operation
    /// must have written nothing but that record. The Idempotency-Key is not used up.
    /// </summary>
    public void CommitFailure() => CommitsFailure = true;

    /// <summary>
    /// Something outside the database that may happen only when everything is committed, such as telling an open page. It is forgotten when
    /// the transaction is rolled back or repeated. It works from every session that joined a transaction of <see cref="Db"/>, must be
    /// quick, and must not fail: nobody could take the commit back.
    /// </summary>
    public void AfterCommit(Action action)
        => ActionsAfterCommit.GetOrCreateValue(Transaction ?? throw new InvalidOperationException("There is no transaction.")).Add(action);

    internal IReadOnlyList<Action> TakeAfterCommit() => ActionsAfterCommit.Remove(Transaction!, out var actions) ? actions : [];

    public async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(sql, parameters);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Runs many statements in few round trips, for imports. They run in order, and the first failure stops them.</summary>
    public async Task ExecuteManyAsync(IEnumerable<SqlStatement> statements)
    {
        foreach (var chunk in statements.Chunk(500))
        {
            await using var batch = new NpgsqlBatch(Connection, Transaction);
            batch.Timeout = Db.CommandTimeout ?? batch.Timeout;
            foreach (var (sql, parameters) in chunk)
            {
#pragma warning disable CA2100 // See the class remarks: SQL is constant, values are parameters.
                var command = new NpgsqlBatchCommand(sql);
#pragma warning restore CA2100
                foreach (var (name, value) in parameters)
                {
                    command.Parameters.AddWithValue(name, value ?? DBNull.Value);
                }

                batch.BatchCommands.Add(command);
            }

            await batch.ExecuteNonQueryAsync(Ct);
        }
    }

    /// <summary>First column of the first row; default when there is no row or the value is NULL.</summary>
    public async Task<T?> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = Command(sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        return await reader.ReadAsync(Ct) && !reader.IsDBNull(0) ? reader.GetFieldValue<T>(0) : default;
    }

    public async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(map);
        await using var command = Command(sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    /// <summary>One row after the other, for results that are too large for the memory. The session can do nothing else until the last row.</summary>
    public async IAsyncEnumerable<T> StreamAsync<T>(string sql, Func<NpgsqlDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        ArgumentNullException.ThrowIfNull(map);
        await using var command = Command(sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            yield return map(reader);
        }
    }

    /// <summary>The first row, or null when nothing matches.</summary>
    public async Task<T?> FirstAsync<T>(string sql, Func<NpgsqlDataReader, T> map, params (string Name, object? Value)[] parameters)
        where T : class
        => (await QueryAsync(sql, map, parameters)).FirstOrDefault();

    public ValueTask DisposeAsync() => _ownsConnection ? Connection.DisposeAsync() : ValueTask.CompletedTask;

    private NpgsqlCommand Command(string sql, (string Name, object? Value)[] parameters)
    {
#pragma warning disable CA2100 // See the class remarks: SQL is constant, values are parameters.
        var command = new NpgsqlCommand(sql, Connection, Transaction);
#pragma warning restore CA2100
        command.CommandTimeout = Db.CommandTimeout ?? command.CommandTimeout;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }
}

public static class ReaderExtensions
{
    /// <summary>Reads a column by name; NULL becomes null/default.</summary>
    public static T? Get<T>(this NpgsqlDataReader reader, string column)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var ordinal = reader.GetOrdinal(column);
        if (reader.IsDBNull(ordinal))
        {
            return default;
        }

        return reader.GetFieldValue<T>(ordinal);
    }

    /// <summary>Row version for the ETag; select it as <c>xmin::text AS etag</c>.</summary>
    public static string ETag(this NpgsqlDataReader reader) => string.Create(CultureInfo.InvariantCulture, $"\"{reader.Get<string>("etag")}\"");
}
