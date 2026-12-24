using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Organization.Infrastructure.DocumentNumbers;
using Xunit;

namespace Pharmacy.TestKit;

/// <summary>
/// Gives each test class a private, freshly migrated PostgreSQL database and drops it afterwards.
/// Needs a running PostgreSQL: start the bundled one with <c>npm run start</c> in <c>tools/db-local</c> (port 5434),
/// or point <c>PHARMACY_TEST_ADMIN_CONNECTION</c> at any PostgreSQL 17+ server whose user may create databases.
/// </summary>
public sealed class PostgreSqlFixture : IAsyncLifetime
{
    // Same scripts and order as the application. New modules add their assembly here.
    private static readonly Assembly[] MigrationAssemblies =
    [
        typeof(SqlMigrator).Assembly, // platform (audit, jobs)
        typeof(DocumentNumberService).Assembly, // organization
        typeof(Pharmacy.Modules.Identity.Infrastructure.AuthService).Assembly,
    ];

    private const string DefaultAdminConnection =
        "Host=127.0.0.1;Port=5434;Username=pms_owner;Password=pms_dev_password;Database=postgres";

    private static readonly SemaphoreSlim TemplateLock = new(1, 1);
    private static string? _template;

    private string _adminConnection = DefaultAdminConnection;
    private string _databaseName = string.Empty;

    /// <summary>Connection string of this fixture's private database.</summary>
    public string ConnectionString { get; private set; } = string.Empty;

    public async Task InitializeAsync()
    {
        _adminConnection = Environment.GetEnvironmentVariable("PHARMACY_TEST_ADMIN_CONNECTION") ?? DefaultAdminConnection;
        _databaseName = $"pms_test_{Guid.NewGuid():N}";

        try
        {
            await using var admin = new NpgsqlConnection(_adminConnection);
            await admin.OpenAsync();
#pragma warning disable CA2100 // The name is a GUID we generated.
            await using var create = new NpgsqlCommand($"CREATE DATABASE {_databaseName} TEMPLATE {await TemplateAsync(_adminConnection)}", admin);
#pragma warning restore CA2100
            await create.ExecuteNonQueryAsync();
        }
        catch (NpgsqlException ex)
        {
            throw new InvalidOperationException(
                "No PostgreSQL available for integration tests. Run `npm run start` in tools/db-local " +
                "or set PHARMACY_TEST_ADMIN_CONNECTION. " + ex.Message, ex);
        }

        ConnectionString = new NpgsqlConnectionStringBuilder(_adminConnection)
        {
            Database = _databaseName,
            MaxPoolSize = 50,
        }.ConnectionString;
    }

    /// <summary>
    /// A database with every migration applied; the private databases are copies of it, which is much faster than
    /// running the scripts for every test class. Its name contains a hash of the scripts, so a changed script gives a
    /// new template and an unchanged one is reused by the next run.
    /// </summary>
    private static async Task<string> TemplateAsync(string adminConnection)
    {
        await TemplateLock.WaitAsync();
        try
        {
            if (_template is not null)
            {
                return _template;
            }

            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                string.Join('\n', MigrationAssemblies.SelectMany(SqlMigrator.FromAssembly).Select(s => s.Name + s.Sql)))))[..16];
            var name = $"pms_template_{hash}";

            await using var admin = new NpgsqlConnection(adminConnection);
            await admin.OpenAsync();
            await ExecuteAsync(admin, "SELECT pg_advisory_lock(7290132)"); // another test process may be doing the same
            try
            {
                await using var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @n", admin);
                exists.Parameters.AddWithValue("n", name);
                if (await exists.ExecuteScalarAsync() is null)
                {
                    // Built under another name and renamed when complete, so an interrupted run never leaves a half-migrated template.
                    var building = $"pms_test_{Guid.NewGuid():N}";
                    await ExecuteAsync(admin, $"CREATE DATABASE {building} ENCODING 'UTF8' TEMPLATE template0");
                    var connection = new NpgsqlConnectionStringBuilder(adminConnection) { Database = building, Pooling = false }.ConnectionString;
                    foreach (var assembly in MigrationAssemblies)
                    {
                        await SqlMigrator.ApplyAsync(connection, SqlMigrator.FromAssembly(assembly));
                    }

                    await ExecuteAsync(admin, $"ALTER DATABASE {building} RENAME TO {name}");
                }
            }
            finally
            {
                await ExecuteAsync(admin, "SELECT pg_advisory_unlock(7290132)");
            }

            return _template = name;
        }
        finally
        {
            TemplateLock.Release();
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
#pragma warning disable CA2100 // Constants and names we generated.
        await using var command = new NpgsqlCommand(sql, connection);
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (_databaseName.Length == 0)
        {
            return;
        }

        await using (var own = new NpgsqlConnection(ConnectionString))
        {
            NpgsqlConnection.ClearPool(own); // only this database: other classes are still running
        }

        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
#pragma warning disable CA2100
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_databaseName} WITH (FORCE)", admin);
#pragma warning restore CA2100
        await drop.ExecuteNonQueryAsync();
    }
}
