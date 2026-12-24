using System.Collections.Concurrent;
using FluentAssertions;
using Npgsql;
using Pharmacy.Modules.Organization.Infrastructure.DocumentNumbers;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

public sealed class DocumentNumberTests(PostgreSqlFixture db) : IClassFixture<PostgreSqlFixture>
{
    [Fact] // US-02-08-AC2, US-02-08-AC3, TS-02-043, TS-02-044 pattern, BR-G-24
    public async Task Parallel_postings_with_rollbacks_produce_gapless_unique_numbers()
    {
        var org = Guid.CreateVersion7();
        var branch = Guid.CreateVersion7();
        var committed = new ConcurrentBag<string>();

        await Parallel.ForEachAsync(Enumerable.Range(0, 200), new ParallelOptions { MaxDegreeOfParallelism = 20 }, async (i, ct) =>
        {
            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);

            var number = await DocumentNumberService.NextAsync(connection, tx, org, branch, "CAI01", "INV", 2026, ct);

            if (i % 10 == 0)
            {
                await tx.RollbackAsync(ct); // 10% of the postings fail after taking a number
                return;
            }

            await tx.CommitAsync(ct);
            committed.Add(number);
        });

        var sequence = committed.Select(n => int.Parse(n[^6..], System.Globalization.CultureInfo.InvariantCulture)).Order().ToList();
        sequence.Should().OnlyHaveUniqueItems();
        sequence.Should().Equal(Enumerable.Range(1, sequence.Count), "a rolled-back posting must give its number back (no gaps)");
        sequence.Should().HaveCount(180);
    }

    [Fact] // US-02-08-AC1
    public async Task Number_format_is_branch_type_year_and_six_digit_sequence()
    {
        var org = Guid.CreateVersion7();
        var branch = Guid.CreateVersion7();
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();

        var first = await DocumentNumberService.NextAsync(connection, tx, org, branch, "CAI01", "INV", 2026);
        var second = await DocumentNumberService.NextAsync(connection, tx, org, branch, "CAI01", "INV", 2026);
        var otherType = await DocumentNumberService.NextAsync(connection, tx, org, branch, "CAI01", "RET", 2026);
        var nextYear = await DocumentNumberService.NextAsync(connection, tx, org, branch, "CAI01", "INV", 2027);

        first.Should().Be("CAI01-INV-2026-000001");
        second.Should().Be("CAI01-INV-2026-000002");
        otherType.Should().Be("CAI01-RET-2026-000001");
        nextYear.Should().Be("CAI01-INV-2027-000001");
    }
}
