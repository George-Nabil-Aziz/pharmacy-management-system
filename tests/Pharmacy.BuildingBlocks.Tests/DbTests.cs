using FluentAssertions;
using Npgsql;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.BuildingBlocks.Tests;

public class DbTests
{
    private const string Server = "Host=127.0.0.1;Username=u;Password=p;Database=d";

    [Theory]
    [InlineData("", 80)]
    [InlineData(";Maximum Pool Size=100", 80)]
    [InlineData(";Maximum Pool Size=50", 50)]
    public void Leaves_connections_of_the_server_for_backups_and_maintenance(string setting, int expected)
        => new NpgsqlConnectionStringBuilder(new Db(Server + setting).ConnectionString).MaxPoolSize.Should().Be(expected);
}
