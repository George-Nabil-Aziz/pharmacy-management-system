using System.Text.Json;
using Microsoft.Extensions.Logging;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.BuildingBlocks.Infrastructure.Jobs;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;

/// <summary>
/// Scans attachments for malware (US-08-05-AC2, AC3): new files first, then those from the time without a scanner. What is left to
/// do is only in the database, so a restart loses nothing. Two runs at once may scan a file twice, but only one records the verdict.
/// </summary>
public sealed partial class AttachmentScanJob(Db db, IFileStorage storage, IMalwareScanner scanner, IDomainEventPublisher events, TimeProvider clock, ILogger<AttachmentScanJob> logger) : IBackgroundJob
{
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(10);

    /// <summary>No new file is started after this time, because the other jobs wait; the next run continues.</summary>
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

    private bool _unavailable;

    private sealed record WaitingFile(Guid Id, Guid OrganizationId, Guid BranchId, Guid PrescriptionId, Guid FileId, Guid UploadedBy);

    public string Name => "prescriptions.attachment-scan";

    public TimeSpan Interval => TimeSpan.Zero; // every tick of the job host

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await DeleteInfectedFilesAsync(cancellationToken);
        if (scanner.IsEnabled && await IsReadyAsync(cancellationToken))
        {
            var (now, started) = (clock.GetUtcNow(), clock.GetTimestamp());
            while (clock.GetElapsedTime(started) < Budget && await NextAsync(now, cancellationToken) is { } file && await ScanAsync(file, cancellationToken))
            {
            }
        }

        await GiveUpAsync(cancellationToken);
    }

    private async Task<bool> IsReadyAsync(CancellationToken ct)
    {
        var ready = await scanner.IsReadyAsync(ct);
        if (ready == _unavailable)
        {
            _unavailable = !ready;
            if (ready) LogAvailable(); else LogUnavailable();
        }

        return ready;
    }

    /// <summary>The file that waited longest and was not tried since <paramref name="runStart"/>. One that always fails cannot hold up the others.</summary>
    private async Task<WaitingFile?> NextAsync(DateTimeOffset runStart, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        return await s.FirstAsync("""
            UPDATE prescriptions.prescription_attachments SET scan_attempted_at = greatest(@now, @start) WHERE id = (
                SELECT id FROM prescriptions.prescription_attachments
                WHERE scan_status IN ('Pending', 'NotScanned') AND (scan_attempted_at IS NULL OR scan_attempted_at < @start)
                ORDER BY scan_status = 'NotScanned', scan_attempted_at NULLS FIRST, id LIMIT 1 FOR NO KEY UPDATE SKIP LOCKED)
            RETURNING id, organization_id, branch_id, prescription_id, file_id, uploaded_by
            """, r => new WaitingFile(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetGuid(3), r.GetGuid(4), r.GetGuid(5)), ("now", clock.GetUtcNow()), ("start", runStart));
    }

    /// <summary>False when the scanner is gone, so there is no point in trying the next file.</summary>
    private async Task<bool> ScanAsync(WaitingFile file, CancellationToken ct)
    {
        ScanResult result;
        try
        {
            await using var content = await storage.OpenReadAsync(file.FileId, ct);
            result = await scanner.ScanAsync(content, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogUnreadable(ex, file.Id); // perhaps only for the moment
            return true;
        }

        switch (result.Verdict)
        {
            case ScanVerdict.Clean:
                await FinishAsync(file, ScanStatus.Clean, ct);
                return true;
            case ScanVerdict.NotScannable:
                LogNoVerdict(file.Id, result.Detail);
                await FinishAsync(file, ScanStatus.ScanFailed, ct);
                return true;
            case ScanVerdict.Infected:
                LogInfected(file.Id, result.Detail);
                await RecordInfectionAsync(file, result.Detail!, ct);
                await DeleteFileAsync(file.Id, file.FileId, ct);
                return true;
            default:
                LogNoVerdict(file.Id, result.Detail);
                if (!await IsReadyAsync(ct))
                {
                    return false;
                }

                // The problem is this file. For a file from the time without a scanner the 10 minutes start now.
                await using (var s = await db.OpenAsync(ct))
                {
                    await s.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET scan_status = 'Pending', scan_requested_at = @now WHERE id = @id AND scan_status = 'NotScanned'", ("now", clock.GetUtcNow()), ("id", file.Id));
                }

                return true;
        }
    }

    private async Task FinishAsync(WaitingFile file, string status, CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        await s.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET scan_status = @status, scan_completed_at = @now WHERE id = @id AND scan_status IN ('Pending', 'NotScanned')",
            ("status", status), ("now", clock.GetUtcNow()), ("id", file.Id));
    }

    /// <summary>Verdict, audit entry and notification are one transaction; the row lock lets only one of two runs find the file still open.</summary>
    private Task<Result> RecordInfectionAsync(WaitingFile file, string signature, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var number = await s.ScalarAsync<string>("SELECT number FROM prescriptions.prescriptions WHERE organization_id = @o AND id = @p", ("o", file.OrganizationId), ("p", file.PrescriptionId));
            if (await s.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET scan_status = 'Infected', scan_completed_at = @now WHERE id = @id AND scan_status IN ('Pending', 'NotScanned', 'ScanFailed')",
                ("now", clock.GetUtcNow()), ("id", file.Id)) == 0)
            {
                return Result.Success();
            }

            await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(file.OrganizationId, file.BranchId, Guid.Empty, "PRESCRIPTIONS.ATTACHMENT_INFECTED", "Prescription", file.PrescriptionId, null,
                JsonSerializer.Serialize(new { attachmentId = file.Id, malwareName = signature }), "job"), s.Ct);
            await events.PublishAsync(new NotificationRequested(s.Transaction!, file.OrganizationId, file.BranchId, NotificationType.AttachmentInfected,
                new Dictionary<string, object?> { ["prescriptionNumber"] = number }, "Prescription", file.PrescriptionId, RecipientUserId: file.UploadedBy), s.Ct);
            return Result.Success();
        }, ct);

    /// <summary>Deletes what an earlier run could not, for example because the application stopped after the verdict.</summary>
    private async Task DeleteInfectedFilesAsync(CancellationToken ct)
    {
        List<(Guid Id, Guid FileId)> files;
        await using (var s = await db.OpenAsync(ct))
        {
            files = await s.QueryAsync("SELECT id, file_id FROM prescriptions.prescription_attachments WHERE scan_status = 'Infected' AND file_deleted_at IS NULL ORDER BY id LIMIT 100", r => (r.GetGuid(0), r.GetGuid(1)));
        }

        foreach (var (id, fileId) in files)
        {
            await DeleteFileAsync(id, fileId, ct);
        }
    }

    private async Task DeleteFileAsync(Guid id, Guid fileId, CancellationToken ct)
    {
        try
        {
            await storage.DeleteAsync(fileId, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogNotDeleted(ex, id);
            return;
        }

        await using var s = await db.OpenAsync(ct);
        await s.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET file_deleted_at = @now WHERE id = @id AND file_deleted_at IS NULL", ("now", clock.GetUtcNow()), ("id", id));
    }

    /// <summary>Also without a scanner: a file that was waiting when scanning was switched off must not wait for ever.</summary>
    private async Task GiveUpAsync(CancellationToken ct)
    {
        await using var s = await db.OpenAsync(ct);
        var failed = await s.ExecuteAsync("""
            UPDATE prescriptions.prescription_attachments SET scan_status = 'ScanFailed', scan_completed_at = @now
            WHERE scan_status = 'Pending' AND coalesce(scan_requested_at, uploaded_at) <= @before
            """, ("now", clock.GetUtcNow()), ("before", clock.GetUtcNow() - GiveUpAfter));
        if (failed > 0)
        {
            LogGivenUp(failed);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The malware scanner does not answer. New attachments stay closed until it does")]
    private partial void LogUnavailable();

    [LoggerMessage(Level = LogLevel.Information, Message = "The malware scanner answers again")]
    private partial void LogAvailable();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Attachment {AttachmentId} contains malware: {Malware}")]
    private partial void LogInfected(Guid attachmentId, string? malware);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Attachment {AttachmentId} got no verdict: {Detail}")]
    private partial void LogNoVerdict(Guid attachmentId, string? detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "The file of attachment {AttachmentId} could not be read for its scan")]
    private partial void LogUnreadable(Exception exception, Guid attachmentId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The infected file of attachment {AttachmentId} could not be deleted; trying again at the next run")]
    private partial void LogNotDeleted(Exception exception, Guid attachmentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} attachments got no verdict within 10 minutes")]
    private partial void LogGivenUp(int count);
}
