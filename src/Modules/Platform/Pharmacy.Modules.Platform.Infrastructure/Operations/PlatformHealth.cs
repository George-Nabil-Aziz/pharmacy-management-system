using System.Diagnostics;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;

namespace Pharmacy.Modules.Platform.Infrastructure.Operations;

public static class HealthStatus
{
    public const string Healthy = "Healthy";

    /// <summary>The pharmacy can work, but somebody has to look.</summary>
    public const string Degraded = "Degraded";

    public const string Unhealthy = "Unhealthy";

    /// <summary>Only of a dependency that is not set up on this server.</summary>
    public const string NotConfigured = "NotConfigured";
}

/// <param name="Name"><c>database</c>, <c>files</c>, <c>jobs</c> or <c>malwareScanner</c>.</param>
/// <param name="Version">Of the program behind it, when it tells one.</param>
public sealed record DependencyHealth(string Name, string Status, int LatencyMs, string? Version = null);

public sealed record HealthReport(string Status, string Version, DateTimeOffset CheckedAt, IReadOnlyList<DependencyHealth> Dependencies);

/// <summary>
/// Whether the application can do its work now (US-10-24, FR-10-052). Without the database or the folder of the files it cannot; without
/// the scanner or the jobs it can for a while. Every check ends after two seconds. The reason of a failure is in the log, not in the answer.
/// </summary>
public sealed class PlatformHealth(Db db, IFileStorage files, IMalwareScanner scanner, TimeProvider clock)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(2);

    /// <summary>Some jobs run every 30 seconds; the longest ones hold the others up for some minutes.</summary>
    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(15);

    /// <summary>The file that publish.ps1 puts beside the program.</summary>
    private static readonly string AppVersion = File.Exists(Path.Combine(AppContext.BaseDirectory, "version.txt"))
        ? File.ReadLines(Path.Combine(AppContext.BaseDirectory, "version.txt")).FirstOrDefault()?.Trim() ?? "" : "development";

    public async Task<HealthReport> CheckAsync(CancellationToken cancellationToken)
    {
        var dependencies = await Task.WhenAll(
            CheckAsync("database", HealthStatus.Unhealthy, async ct =>
            {
                await using var s = await db.OpenAsync(ct);
                return (HealthStatus.Healthy, await s.ScalarAsync<string>("SHOW server_version"));
            }, cancellationToken),
            CheckAsync("files", HealthStatus.Unhealthy, async ct =>
            {
                await files.CheckAsync(ct);
                return (HealthStatus.Healthy, null);
            }, cancellationToken),
            CheckAsync("jobs", HealthStatus.Degraded, async ct =>
            {
                await using var s = await db.OpenAsync(ct);
                var last = await s.ScalarAsync<DateTimeOffset?>("SELECT max(last_finished_at) FROM platform.job_runs");
                return (clock.GetUtcNow() - last < LongestPause ? HealthStatus.Healthy : HealthStatus.Degraded, null);
            }, cancellationToken),
            CheckAsync("malwareScanner", HealthStatus.Degraded, async ct
                => (!scanner.IsEnabled ? HealthStatus.NotConfigured : await scanner.IsReadyAsync(ct) ? HealthStatus.Healthy : HealthStatus.Degraded, null), cancellationToken));
        var worst = new[] { HealthStatus.Unhealthy, HealthStatus.Degraded }.FirstOrDefault(s => dependencies.Any(d => d.Status == s)) ?? HealthStatus.Healthy;
        return new HealthReport(worst, AppVersion, clock.GetUtcNow(), dependencies);
    }

    private static async Task<DependencyHealth> CheckAsync(string name, string whenItFails, Func<CancellationToken, Task<(string Status, string? Version)>> check, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Limit);
        try
        {
            // Also ends the wait for something that does not listen to the cancellation, such as a folder in a dead network.
            var (status, version) = await Task.Run(() => check(limit.Token), limit.Token).WaitAsync(limit.Token);
            return new DependencyHealth(name, status, Elapsed(), version);
        }
#pragma warning disable CA1031 // Whatever goes wrong is the answer.
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            return new DependencyHealth(name, whenItFails, Elapsed());
        }

        int Elapsed() => (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }
}
