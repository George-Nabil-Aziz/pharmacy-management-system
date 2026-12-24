using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Infrastructure.Files;

namespace Pharmacy.IntegrationTests;

/// <summary>The client of the ClamAV daemon against a server that speaks its protocol (OD-G-01). A real ClamAV is a manual check (MC-07, DEPLOYMENT-ARCHITECTURE §4.2).</summary>
public sealed class ClamAvScannerTests
{
    private static ClamAvScanner Scanner(int port, int timeout = 30) => new(new ClamAvOptions { Host = "127.0.0.1", Port = port, TimeoutSeconds = timeout });

    private static async Task<ScanResult> ScanAsync(ClamAvScanner scanner, byte[] file)
    {
        using var content = new MemoryStream(file);
        return await scanner.ScanAsync(content, CancellationToken.None);
    }

    private static int UnusedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Theory] // US-08-05-AC2, US-08-05-AC3, FR-08-012: only the exact answer makes a file clean
    [InlineData("a normal picture", ScanVerdict.Clean, null)]
    [InlineData("HARMFUL", ScanVerdict.Infected, "Eicar-Test-Signature")]
    [InlineData("COMPLEX", ScanVerdict.NotScannable, "Heuristics.Limits.Exceeded.MaxScanTime")]
    [InlineData("STRANGE", ScanVerdict.NoAnswer, "stream: OK, I think")]
    [InlineData("MEMORY", ScanVerdict.NoAnswer, "stream: Can't allocate memory ERROR")]
    [InlineData("BROKEN", ScanVerdict.NoAnswer, "The connection was closed without a complete answer.")]
    [InlineData("SILENT", ScanVerdict.NoAnswer, "The connection was closed without a complete answer.")]
    public async Task Answers(string file, ScanVerdict verdict, string? detail)
    {
        using var clamd = new FakeClamd();

        (await ScanAsync(Scanner(clamd.Port), Encoding.ASCII.GetBytes(file))).Should().Be(new ScanResult(verdict, detail));
    }

    [Fact] // the file arrives complete, in several parts
    public async Task A_large_file_is_streamed()
    {
        using var clamd = new FakeClamd();
        var file = new byte[10 * 1024 * 1024 + 17];
        new Random(1).NextBytes(file);

        (await ScanAsync(Scanner(clamd.Port), file)).Verdict.Should().Be(ScanVerdict.Clean);

        clamd.Files.Should().ContainSingle().Which.AsSpan().SequenceEqual(file).Should().BeTrue();
    }

    [Theory] // StreamMaxLength of clamd
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_file_above_the_limit_of_the_scanner_is_never_clean(bool hangsUpEarly)
    {
        using var clamd = new FakeClamd { MaxLength = 100_000, HangsUpEarly = hangsUpEarly };

        var verdict = (await ScanAsync(Scanner(clamd.Port), new byte[8 * 1024 * 1024])).Verdict;

        // When the connection breaks off, the operating system may drop the answer.
        if (hangsUpEarly) verdict.Should().BeOneOf(ScanVerdict.NotScannable, ScanVerdict.NoAnswer);
        else verdict.Should().Be(ScanVerdict.NotScannable);
    }

    [Fact]
    public async Task An_answer_before_the_end_of_the_file_does_not_count()
    {
        using var clamd = new FakeClamd { EarlyAnswer = "stream: OK\0" };

        (await ScanAsync(Scanner(clamd.Port), new byte[20 * 1024 * 1024])).Verdict.Should().Be(ScanVerdict.NoAnswer);
    }

    [Fact] // no answer and a refused connection
    public async Task A_scanner_that_is_slow_or_gone_gives_no_verdict()
    {
        using var clamd = new FakeClamd();
        (await ScanAsync(Scanner(clamd.Port, timeout: 1), "SLOW"u8.ToArray())).Should().Be(new ScanResult(ScanVerdict.NoAnswer, "No answer in time."));
        (await Scanner(clamd.Port).IsReadyAsync(CancellationToken.None)).Should().BeTrue();

        var gone = Scanner(UnusedPort());
        (await ScanAsync(gone, "x"u8.ToArray())).Verdict.Should().Be(ScanVerdict.NoAnswer);
        (await gone.IsReadyAsync(CancellationToken.None)).Should().BeFalse();
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Text)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Theory] // OD-G-01, owner decision of 2026-12-24
    [InlineData(null, true, LogLevel.Warning, "OFF")]
    [InlineData(" ", false, LogLevel.Information, "OFF")]
    [InlineData("10.0.0.5", true, LogLevel.Information, "ON: ClamAV at 10.0.0.5:3310")]
    public void The_start_says_whether_files_are_scanned(string? host, bool production, LogLevel level, string text)
    {
        var logger = new ListLogger();

        new ClamAvScanner(new ClamAvOptions { Host = host }).LogState(logger, production);

        logger.Entries.Should().ContainSingle().Which.Should().Match<(LogLevel Level, string Text)>(e => e.Level == level && e.Text.Contains(text));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(3310, 0)]
    public void Impossible_settings_stop_the_start(int port, int timeout)
        => new ClamAvOptions { Port = port, TimeoutSeconds = timeout }.Invoking(o => o.Validate()).Should().Throw<InvalidOperationException>().WithMessage("MalwareScanner:*");
}
