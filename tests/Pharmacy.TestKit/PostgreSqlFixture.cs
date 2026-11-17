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
    private const string DefaultAdminConnection =
        "Host=127.0.0.1;Port=5434;Username=pms_owner;Password=pms_dev_password;Database=postgres";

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
            await using var create = new NpgsqlCommand($"CREATE DATABASE {_databaseName} ENCODING 'UTF8' TEMPLATE template0", admin);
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

        // Same scripts the application runs. New modules add their assembly here.
        await SqlMigrator.ApplyAsync(ConnectionString, SqlMigrator.FromAssembly(typeof(SqlMigrator).Assembly)); // platform (audit, ...)
        await SqlMigrator.ApplyAsync(ConnectionString, SqlMigrator.FromAssembly(typeof(DocumentNumberService).Assembly)); // organization
        await SqlMigrator.ApplyAsync(ConnectionString, SqlMigrator.FromAssembly(typeof(Pharmacy.Modules.Identity.Infrastructure.AuthService).Assembly)); // identity
    }

    public async Task DisposeAsync()
    {
        if (_databaseName.Length == 0)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
#pragma warning disable CA2100
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {_databaseName} WITH (FORCE)", admin);
#pragma warning restore CA2100
        await drop.ExecuteNonQueryAsync();
    }
}
