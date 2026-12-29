using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Email;
using Pharmacy.TestKit;

namespace Pharmacy.IntegrationTests;

/// <summary>The e-mail queue: same transaction as the change, retries, and no token left behind.</summary>
public sealed class EmailJobTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>, IAsyncLifetime
{
    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 24, 8, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Just enough SMTP to accept or refuse one message per connection.</summary>
    private sealed class SmtpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public SmtpServer()
        {
            _listener.Start();
            _ = AcceptAsync();
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public bool Refuse { get; set; }

        public List<string> Messages { get; } = [];

        public void Dispose() => _listener.Dispose();

        private async Task AcceptAsync()
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync();
                using var reader = new StreamReader(client.GetStream());
                await using var writer = new StreamWriter(client.GetStream()) { NewLine = "\r\n", AutoFlush = true };
                await writer.WriteLineAsync("220 test");
                while (await reader.ReadLineAsync() is { } line)
                {
                    if (line == "DATA")
                    {
                        await writer.WriteLineAsync("354 go");
                        var message = "";
                        while (await reader.ReadLineAsync() is { } text && text != ".") message += text + "\n";
                        Messages.Add(message);
                    }

                    await writer.WriteLineAsync(line.StartsWith("RCPT", StringComparison.Ordinal) && Refuse ? "550 refused" : "250 ok");
                }
            }
        }
    }

    private readonly MutableClock _clock = new();

    private Db Db => new(fixture.ConnectionString);

    public Task InitializeAsync() => ExecuteAsync("DELETE FROM platform.emails");

    public Task DisposeAsync() => Task.CompletedTask;

    private EmailJob Job(SmtpServer? server) => new(Db, new EmailOptions { SmtpHost = server is null ? null : "127.0.0.1", SmtpPort = server?.Port ?? 0, UseTls = false }, _clock);

    private Task<Result> QueueAsync(bool commit = true) => Db.TransactAsync(async s =>
    {
        await OutgoingEmails.EnqueueAsync(s, Guid.CreateVersion7(), "sara@example.eg", "Subject", "Hello token=abc", _clock.Now.UtcDateTime);
        return commit ? Result.Success() : Result.Failure(new Error("X", "X", ErrorKind.Conflict));
    });

    private async Task<(string Status, int Attempts, bool HasBody)> RowAsync()
    {
        await using var s = await Db.OpenAsync();
        var row = await s.FirstAsync("SELECT status, attempts, body IS NOT NULL FROM platform.emails", r => new { S = r.GetString(0), A = r.GetInt32(1), B = r.GetBoolean(2) });
        return (row!.S, row.A, row.B);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var s = await Db.OpenAsync();
        await s.ExecuteAsync(sql);
    }

    [Fact]
    public async Task An_email_is_sent_once_and_its_body_is_erased()
    {
        using var server = new SmtpServer();
        await QueueAsync();

        await Job(server).RunAsync(CancellationToken.None);
        await Job(server).RunAsync(CancellationToken.None);

        server.Messages.Should().ContainSingle().Which.Should().Contain("token=3Dabc").And.Contain("To: sara@example.eg");
        (await RowAsync()).Should().Be(("Sent", 1, false));
    }

    [Fact]
    public async Task A_rolled_back_operation_sends_nothing()
    {
        await QueueAsync(commit: false);

        await using var s = await Db.OpenAsync();
        (await s.ScalarAsync<long>("SELECT count(*) FROM platform.emails")).Should().Be(0);
    }

    [Fact]
    public async Task Without_a_mail_server_the_email_stays_queued()
    {
        await QueueAsync();

        await Job(null).RunAsync(CancellationToken.None);

        (await RowAsync()).Should().Be(("Queued", 0, true));
    }

    [Fact] // NFR-01-014: retried for at least 24 hours
    public async Task A_refused_email_is_retried_later_and_finally_given_up_without_its_body()
    {
        using var server = new SmtpServer { Refuse = true };
        var start = _clock.Now;
        await QueueAsync();

        await Job(server).RunAsync(CancellationToken.None);
        await Job(server).RunAsync(CancellationToken.None); // too early for the second attempt
        (await RowAsync()).Should().Be(("Queued", 1, true));

        while ((await RowAsync()).Status == "Queued")
        {
            _clock.Now = _clock.Now.AddMinutes(1);
            await Job(server).RunAsync(CancellationToken.None);
        }

        (await RowAsync()).Should().Be(("Failed", EmailJob.MaxAttempts, false));
        (_clock.Now - start).Should().BeGreaterThan(TimeSpan.FromHours(24));
        server.Messages.Should().BeEmpty();
    }

    [Fact] // US-10-15-AC1, FR-10-034: after 1, 5 and 30 minutes, then never again
    public async Task An_email_with_waiting_times_of_its_own_is_given_up_after_them()
    {
        using var server = new SmtpServer { Refuse = true };
        await Db.TransactAsync(async s =>
        {
            await OutgoingEmails.EnqueueAsync(s, Guid.CreateVersion7(), "sara@example.eg", "Subject", "Hello", _clock.Now.UtcDateTime, [1, 5, 30]);
            return Result.Success();
        });
        var (start, attempts) = (_clock.Now, new List<int>());

        for (var minute = 0; minute <= 60; minute++)
        {
            _clock.Now = start.AddMinutes(minute);
            var before = (await RowAsync()).Attempts;
            await Job(server).RunAsync(CancellationToken.None);
            if ((await RowAsync()).Attempts > before) attempts.Add(minute);
        }

        attempts.Should().Equal(0, 1, 6, 36);
        (await RowAsync()).Should().Be(("Failed", 4, false));
    }

    /// <summary>The host as in production: the background jobs run.</summary>
    private sealed class ProductionFactory(string connectionString, params (string Key, string Value)[] settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:Default", connectionString);
            builder.UseSetting("Auth:SigningKeyPem", ECDsa.Create(ECCurve.NamedCurves.nistP256).ExportPkcs8PrivateKeyPem());
            builder.UseSetting("Files:RootPath", Path.Combine(AppContext.BaseDirectory, "test-files"));
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
        }
    }

    [Fact]
    public async Task The_host_runs_the_job_and_reads_the_mail_server_from_configuration()
    {
        using var server = new SmtpServer();
        _clock.Now = DateTimeOffset.UtcNow;
        await QueueAsync();
        await using var factory = new ProductionFactory(fixture.ConnectionString, ("Email:SmtpHost", "127.0.0.1"),
            ("Email:SmtpPort", server.Port.ToString(CultureInfo.InvariantCulture)), ("Email:UseTls", "false"), ("App:PublicUrl", "https://pharmacy.example.eg"));

        using var client = factory.CreateClient();

        for (var i = 0; i < 100 && (await RowAsync()).Status != "Sent"; i++) await Task.Delay(100);
        (await RowAsync()).Should().Be(("Sent", 1, false));
    }

    [Fact]
    public void A_mail_server_without_the_public_address_is_refused_at_startup()
    {
        using var factory = new ProductionFactory(fixture.ConnectionString, ("Email:SmtpHost", "127.0.0.1"));

        var start = () => factory.CreateClient();

        start.Should().Throw<InvalidOperationException>().WithMessage("App:PublicUrl*");
    }
}
