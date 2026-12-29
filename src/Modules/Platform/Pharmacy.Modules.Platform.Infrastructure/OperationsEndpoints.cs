using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Platform.Infrastructure.Operations;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>State of the server: health, background jobs, backups and restore drills (US-10-24, SPEC-10 §10).</summary>
internal static class OperationsEndpoints
{
    private const string Read = "settings.operations.read";
    private const string Manage = "settings.operations.manage";

    public static void Map(IEndpointRouteBuilder app)
    {
        // For the scripts on the server itself: one word, and no detail about anything behind it (NFR-G-07). The web server does not pass it on.
        app.MapGet("/health/ready", async (PlatformHealth health, CancellationToken ct) =>
        {
            var status = (await health.CheckAsync(ct)).Status;
            return Results.Text(status, statusCode: status == HealthStatus.Unhealthy ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK);
        }).AllowAnonymous();

        var api = app.MapGroup("/api/v1/platform");
        api.MapGet("/health", async (PlatformHealth health, CancellationToken ct) => Results.Ok(await health.CheckAsync(ct))).RequirePermission(Read);

        api.MapGet("/jobs", async (JobMonitor jobs, CancellationToken ct) => Results.Ok(new { items = await jobs.ListAsync(ct) })).RequirePermission(Read);
        api.MapPost("/jobs/runs/{runId:guid}/retry", async (Guid runId, HttpContext http, JobMonitor jobs, CancellationToken ct) =>
        {
            var result = await jobs.RetryAsync(http.Actor(), runId, ct);
            return result.IsSuccess ? Results.Accepted("/api/v1/platform/jobs") : http.Problem(result.Error!);
        }).RequirePermission(Manage);

        api.MapGet("/backups", async (HttpContext http, BackupMonitor backups, CancellationToken ct) => Results.Ok(await backups.StatusAsync(http.Actor(), ct))).RequirePermission(Read);
        api.MapGet("/restore-drills", async (int? page, int? pageSize, HttpContext http, BackupMonitor backups, CancellationToken ct) =>
        {
            var result = await backups.DrillsAsync(http.Actor(), page, pageSize, ct);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission(Read);
        api.MapPost("/restore-drills", async (RestoreDrillInput input, HttpContext http, BackupMonitor backups, CancellationToken ct)
            => http.ReplyCreated(await backups.RecordDrillAsync(http.Actor(), input, ct), _ => "/api/v1/platform/restore-drills")).RequirePermission(Manage);
    }
}
