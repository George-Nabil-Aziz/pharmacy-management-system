namespace Pharmacy.BuildingBlocks.Infrastructure.Jobs;

/// <summary>
/// A recurring job (nightly expiry flagging, low-stock scan, reconciliation, ...). Jobs must be idempotent: running
/// one twice, or re-running it after a failure, must never double a business effect. The first release runs jobs
/// in-process as hosted services (ADR-007 amended, DEFERRED-SCOPE D-15); swapping the host for Hangfire later does
/// not change job classes.
/// </summary>
public interface IBackgroundJob
{
    /// <summary>Unique job name, <c>module.job-name</c> in kebab case (for example <c>inventory.near-expiry-scan</c>).</summary>
    string Name { get; }

    /// <summary>Minimum time between two runs.</summary>
    TimeSpan Interval { get; }

    Task RunAsync(CancellationToken cancellationToken);
}
