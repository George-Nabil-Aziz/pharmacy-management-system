using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Pharmacy.BuildingBlocks.Infrastructure.Files;

/// <summary>The configuration section <c>MalwareScanner</c>.</summary>
public sealed class ClamAvOptions
{
    /// <summary>Address of clamd. Empty: no scanning.</summary>
    public string? Host { get; set; }

    public int Port { get; set; } = 3310;

    /// <summary>Longest time for one file, from connecting to the answer.</summary>
    public int TimeoutSeconds { get; set; } = 60;

    public void Validate()
    {
        if (Port is < 1 or > 65535 || TimeoutSeconds is < 1 or > 600)
        {
            throw new InvalidOperationException("MalwareScanner:Port must be 1 to 65535 and MalwareScanner:TimeoutSeconds 1 to 600.");
        }
    }
}

/// <summary>
/// Client of the ClamAV daemon: the commands PING and INSTREAM of its protocol over TCP (man page clamd(8)). A file is clean only
/// when all of it was sent and the answer is exactly <c>stream: OK</c>.
/// </summary>
public sealed partial class ClamAvScanner(ClamAvOptions options) : IMalwareScanner
{
    private const int ChunkSize = 64 * 1024;
    private const int LongestAnswer = 1024;
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(5);

    public bool IsEnabled => !string.IsNullOrWhiteSpace(options.Host);

    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken)
        => await AskAsync("zPING\0", null, PingTimeout, cancellationToken) is { Text: "PONG" };

    public async Task<ScanResult> ScanAsync(Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var answer = await AskAsync("zINSTREAM\0", content, TimeSpan.FromSeconds(options.TimeoutSeconds), cancellationToken);
        const string prefix = "stream: ", found = " FOUND";
        if (answer.Text is not { } text)
        {
            return new ScanResult(ScanVerdict.NoAnswer, answer.Problem);
        }

        if (text == "stream: OK")
        {
            return answer.SentAll ? new ScanResult(ScanVerdict.Clean) : new ScanResult(ScanVerdict.NoAnswer, "The answer came before the whole file was sent.");
        }

        if (text.StartsWith(prefix, StringComparison.Ordinal) && text.EndsWith(found, StringComparison.Ordinal) && text.Length > prefix.Length + found.Length)
        {
            var name = text[prefix.Length..^found.Length];

            // With AlertExceedsMax clamd reports a file that it could not check completely like malware.
            return new ScanResult(name.StartsWith("Heuristics.Limits.Exceeded", StringComparison.Ordinal) ? ScanVerdict.NotScannable : ScanVerdict.Infected, name);
        }

        return new ScanResult(text.Contains("size limit exceeded", StringComparison.Ordinal) ? ScanVerdict.NotScannable : ScanVerdict.NoAnswer, text);
    }

    private sealed record Answer(string? Text, bool SentAll, string? Problem = null);

    private async Task<Answer> AskAsync(string command, Stream? content, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(options.Host!.Trim(), options.Port, limit.Token);
            await using var stream = client.GetStream();

            // Reads from the start, because clamd answers and hangs up in the middle of a file that is too large.
            var answer = ReadAnswerAsync(stream, limit.Token);
            var sentAll = await SendAsync(stream, command, content, limit.Token);
            return await answer is { } text ? new Answer(text, sentAll) : new Answer(null, sentAll, "The connection was closed without a complete answer.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Answer(null, false, "No answer in time.");
        }
        catch (SocketException ex)
        {
            return new Answer(null, false, ex.Message);
        }
    }

    /// <summary>False when clamd hung up before the end.</summary>
    private static async Task<bool> SendAsync(NetworkStream stream, string command, Stream? content, CancellationToken cancellationToken)
    {
        if (!await TryWriteAsync(stream, Encoding.ASCII.GetBytes(command), cancellationToken))
        {
            return false;
        }

        if (content is null)
        {
            return true;
        }

        // Each part starts with its length in four bytes; the length 0 ends the file.
        var buffer = new byte[sizeof(int) + ChunkSize];
        int read;
        do
        {
            read = await content.ReadAsync(buffer.AsMemory(sizeof(int)), cancellationToken);
            BinaryPrimitives.WriteInt32BigEndian(buffer, read);
            if (!await TryWriteAsync(stream, buffer.AsMemory(0, sizeof(int) + read), cancellationToken))
            {
                return false;
            }
        }
        while (read > 0);

        return true;
    }

    private static async Task<bool> TryWriteAsync(NetworkStream stream, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        try
        {
            await stream.WriteAsync(bytes, cancellationToken);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>The text before the closing NUL character; null when it does not come.</summary>
    private static async Task<string?> ReadAnswerAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        var buffer = new byte[LongestAnswer];
        var length = 0;
        try
        {
            while (length < buffer.Length && await stream.ReadAsync(buffer.AsMemory(length), cancellationToken) is > 0 and var read)
            {
                length += read;
                if (Array.IndexOf(buffer, (byte)0, 0, length) is >= 0 and var end)
                {
                    return Encoding.UTF8.GetString(buffer, 0, end).Trim();
                }
            }
        }
        catch (IOException)
        {
            // clamd hung up
        }

        return null;
    }

    /// <summary>Says at the start whether uploads are scanned; without a scanner in production it is a warning (OD-G-01).</summary>
    public void LogState(ILogger logger, bool isProduction)
    {
        if (IsEnabled)
        {
            LogOn(logger, options.Host!, options.Port);
        }
        else
        {
            LogOff(logger, isProduction ? LogLevel.Warning : LogLevel.Information);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Malware scanning of uploads is ON: ClamAV at {Host}:{Port}")]
    private static partial void LogOn(ILogger logger, string host, int port);

    [LoggerMessage(Message = "Malware scanning of uploads is OFF: MalwareScanner:Host is not configured, so uploaded files are used without a check")]
    private static partial void LogOff(ILogger logger, LogLevel level);
}
