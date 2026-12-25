using System.Reflection;
using Npgsql;

namespace Pharmacy.BuildingBlocks.Infrastructure.Database;

/// <summary>A named SQL migration script.</summary>
public sealed record SqlScript(string Name, string Sql);

/// <summary>
/// Applies embedded <c>.sql</c> migration scripts in name order, each in its own transaction, and records them in
/// <c>public.schema_migrations</c>. Used by the application's migration command and by the integration-test fixture,
/// so both run exactly the same scripts.
/// </summary>
public static class SqlMigrator
{
    /// <summary>Reads every embedded resource ending in <c>.sql</c>, ordered by file name (use 0001_, 0002_ prefixes).</summary>
    public static IReadOnlyList<SqlScript> FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var scripts = new List<SqlScript>();
        foreach (var resource in assembly.GetManifestResourceNames()
                     .Where(n => n.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                     .OrderBy(n => FileNameOf(n), StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            scripts.Add(new SqlScript(FileNameOf(resource), reader.ReadToEnd()));
        }

        return scripts;
    }

    public static async Task ApplyAsync(string connectionString, IEnumerable<SqlScript> scripts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        // Two processes starting at the same time must not apply the same script twice: serialize on an advisory lock.
        // The lock is session-level, so it is released explicitly (pooled connections keep their session).
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_lock(7290131)", connection))
        {
            await lockCommand.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            await ApplyLockedAsync(connection, scripts, cancellationToken);
        }
        finally
        {
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(7290131)", connection);
            await unlock.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    private static async Task ApplyLockedAsync(NpgsqlConnection connection, IEnumerable<SqlScript> scripts, CancellationToken cancellationToken)
    {
        await using (var create = new NpgsqlCommand(
            "CREATE TABLE IF NOT EXISTS public.schema_migrations (name text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())", connection))
        {
            await create.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var script in scripts.OrderBy(s => s.Name, StringComparer.Ordinal))
        {
            await using var check = new NpgsqlCommand("SELECT 1 FROM public.schema_migrations WHERE name = @n", connection);
            check.Parameters.AddWithValue("n", script.Name);
            if (await check.ExecuteScalarAsync(cancellationToken) is not null)
            {
                continue;
            }

            await using var tx = await connection.BeginTransactionAsync(cancellationToken);
#pragma warning disable CA2100 // Script text comes from embedded resources we ship, never from user input.
            await using (var run = new NpgsqlCommand(script.Sql, connection, tx))
#pragma warning restore CA2100
            {
                try
                {
                    await run.ExecuteNonQueryAsync(cancellationToken);
                }
                catch (PostgresException ex)
                {
                    throw new InvalidOperationException($"The migration {script.Name} failed and left nothing; those before it are applied. {ex.MessageText} ({ex.SqlState})", ex);
                }
            }

            await using (var record = new NpgsqlCommand("INSERT INTO public.schema_migrations (name) VALUES (@n)", connection, tx))
            {
                record.Parameters.AddWithValue("n", script.Name);
                await record.ExecuteNonQueryAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
        }
    }

    // "Assembly.Namespace.Migrations.0001_Name.sql" -> "0001_Name.sql"
    private static string FileNameOf(string resourceName)
    {
        var withoutExt = resourceName[..^4];
        var dot = withoutExt.LastIndexOf('.');
        return dot < 0 ? resourceName : resourceName[(dot + 1)..];
    }
}
