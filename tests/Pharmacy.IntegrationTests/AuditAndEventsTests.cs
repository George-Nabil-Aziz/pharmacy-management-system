using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Events;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

public sealed class AuditAndEventsTests(PostgreSqlFixture db) : IClassFixture<PostgreSqlFixture>
{
    private static readonly Guid Org = Guid.CreateVersion7();

    private static AuditEntry Sample(string action = "inventory.adjustment.posted") => new(
        Org, null, Guid.CreateVersion7(), action, "StockAdjustment", Guid.CreateVersion7(),
        BeforeJson: null, AfterJson: """{"quantity":5}""", CorrelationId: Guid.NewGuid().ToString());

    private async Task<long> CountAuditAsync()
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM platform.audit_logs WHERE organization_id = @org", connection);
        command.Parameters.AddWithValue("org", Org);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    [Fact] // US-10-01-AC1, BR-G-16: the audit row is written in the same transaction as the business change
    public async Task Audit_row_is_committed_with_the_transaction_and_rolled_back_with_it()
    {
        var before = await CountAuditAsync();

        await using (var connection = new NpgsqlConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            await using var tx = await connection.BeginTransactionAsync();
            await AuditWriter.WriteAsync(connection, tx, Sample());
            await tx.RollbackAsync();
        }

        (await CountAuditAsync()).Should().Be(before, "a rolled-back business change must leave no audit row");

        await using (var connection = new NpgsqlConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            await using var tx = await connection.BeginTransactionAsync();
            await AuditWriter.WriteAsync(connection, tx, Sample());
            await tx.CommitAsync();
        }

        (await CountAuditAsync()).Should().Be(before + 1);
    }

    [Theory] // US-10-01-AC6, TS-10-005, BR-G-25: ledger rows are never updated or deleted
    [InlineData("UPDATE platform.audit_logs SET action = 'tampered'")]
    [InlineData("DELETE FROM platform.audit_logs")]
    [InlineData("TRUNCATE platform.audit_logs")]
    public async Task Audit_log_is_append_only(string statement)
    {
        await using (var seed = new NpgsqlConnection(db.ConnectionString))
        {
            await seed.OpenAsync();
            await using var tx = await seed.BeginTransactionAsync();
            await AuditWriter.WriteAsync(seed, tx, Sample());
            await tx.CommitAsync();
        }

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        var act = async () => await new NpgsqlCommand(statement, connection).ExecuteNonQueryAsync();

        (await act.Should().ThrowAsync<PostgresException>()).Which.MessageText.Should().Contain("append-only");
    }

    private sealed record SaleCompleted(Guid SaleId) : IDomainEvent;

    private sealed class CountingHandler : IDomainEventSubscriber<SaleCompleted>
    {
        public List<Guid> Seen { get; } = [];

        public Task HandleAsync(SaleCompleted domainEvent, CancellationToken cancellationToken)
        {
            Seen.Add(domainEvent.SaleId);
            return Task.CompletedTask;
        }
    }

    private sealed class FailingHandler : IDomainEventSubscriber<SaleCompleted>
    {
        public Task HandleAsync(SaleCompleted domainEvent, CancellationToken cancellationToken)
            => throw new InvalidOperationException("handler failed");
    }

    [Fact] // D-13: in-process events replace the outbox in the first release
    public async Task Published_event_reaches_every_registered_handler()
    {
        var first = new CountingHandler();
        var second = new CountingHandler();
        var services = new ServiceCollection()
            .AddSingleton<IDomainEventSubscriber<SaleCompleted>>(first)
            .AddSingleton<IDomainEventSubscriber<SaleCompleted>>(second)
            .AddSingleton<IDomainEventPublisher, InProcessDomainEventPublisher>()
            .BuildServiceProvider();
        var saleId = Guid.CreateVersion7();

        await services.GetRequiredService<IDomainEventPublisher>().PublishAsync(new SaleCompleted(saleId));

        first.Seen.Should().Equal(saleId);
        second.Seen.Should().Equal(saleId);
    }

    [Fact] // a failing handler must fail the publisher so the caller's transaction rolls back
    public async Task Handler_failure_propagates_to_the_caller()
    {
        var services = new ServiceCollection()
            .AddSingleton<IDomainEventSubscriber<SaleCompleted>, FailingHandler>()
            .AddSingleton<IDomainEventPublisher, InProcessDomainEventPublisher>()
            .BuildServiceProvider();

        var act = async () => await services.GetRequiredService<IDomainEventPublisher>().PublishAsync(new SaleCompleted(Guid.CreateVersion7()));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("handler failed");
    }
}
