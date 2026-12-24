using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Pharmacy.IntegrationTests;

/// <summary>
/// A server on a local port that speaks the protocol of the ClamAV daemon (PING, INSTREAM). What it answers depends on a word in the
/// file, so no test needs real malware; the EICAR test file on a disk would alarm the virus scanner of the developer.
/// </summary>
internal sealed class FakeClamd : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();

    public FakeClamd()
    {
        _listener.Start();
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>StreamMaxLength of clamd.conf.</summary>
    public int MaxLength { get; init; } = 100 * 1024 * 1024;

    /// <summary>Hangs up while the client is still sending, instead of reading to the end first.</summary>
    public bool HangsUpEarly { get; init; }

    /// <summary>Sent as soon as the command arrives, without reading the file.</summary>
    public string? EarlyAnswer { get; init; }

    /// <summary>Answers wait for this.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    /// <summary>The complete files that arrived.</summary>
    public List<byte[]> Files { get; } = [];

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Dispose();
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (true)
            {
                _ = ServeAsync(await _listener.AcceptTcpClientAsync(), _stop.Token);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            // stopped
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        using var connection = client;
        try
        {
            var stream = client.GetStream();
            var command = new List<byte>();
            var one = new byte[1];
            while (await stream.ReadAsync(one, stop) == 1 && one[0] != 0) command.Add(one[0]);
            switch (Encoding.ASCII.GetString([.. command]))
            {
                case "zPING":
                    await stream.WriteAsync("PONG\0"u8.ToArray(), stop);
                    break;
                case "zINSTREAM":
                    await ScanAsync(stream, stop);
                    break;
                default:
                    await stream.WriteAsync("UNKNOWN COMMAND\0"u8.ToArray(), stop);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // the client is gone, or the test is over
        }
    }

    private async Task ScanAsync(NetworkStream stream, CancellationToken stop)
    {
        if (EarlyAnswer is not null)
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(EarlyAnswer), stop);
            return;
        }

        using var file = new MemoryStream();
        var length = new byte[4];
        while (true)
        {
            await stream.ReadExactlyAsync(length, stop);
            var size = BinaryPrimitives.ReadInt32BigEndian(length);
            if (size == 0) break;
            var part = new byte[size];
            await stream.ReadExactlyAsync(part, stop);
            file.Write(part);
            if (file.Length > MaxLength)
            {
                await stream.WriteAsync("INSTREAM size limit exceeded. ERROR\0"u8.ToArray(), stop);
                if (!HangsUpEarly) await stream.CopyToAsync(Stream.Null, stop);
                return;
            }
        }

        var content = file.ToArray();
        lock (Files) Files.Add(content);
        await Gate.WaitAsync(stop);
        var text = Encoding.Latin1.GetString(content);
        if (text.Contains("SLOW", StringComparison.Ordinal)) await Task.Delay(Timeout.Infinite, stop);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            text.Contains("HARMFUL", StringComparison.Ordinal) ? "stream: Eicar-Test-Signature FOUND\0"
            : text.Contains("COMPLEX", StringComparison.Ordinal) ? "stream: Heuristics.Limits.Exceeded.MaxScanTime FOUND\0"
            : text.Contains("BROKEN", StringComparison.Ordinal) ? "stream: O"
            : text.Contains("STRANGE", StringComparison.Ordinal) ? "stream: OK, I think\0"
            : text.Contains("MEMORY", StringComparison.Ordinal) ? "stream: Can't allocate memory ERROR\0"
            : text.Contains("SILENT", StringComparison.Ordinal) ? ""
            : "stream: OK\0"), stop);
    }
}
