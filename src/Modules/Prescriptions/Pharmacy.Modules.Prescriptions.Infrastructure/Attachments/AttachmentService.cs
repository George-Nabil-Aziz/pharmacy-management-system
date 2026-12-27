using System.Security.Cryptography;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Infrastructure.Files;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;

/// <param name="IsDuplicate">The same file is attached to this prescription more than once.</param>
public sealed record AttachmentView(Guid AttachmentId, string ContentType, long SizeBytes, string Sha256, string ScanStatus, DateTimeOffset? ScanCompletedAt, Guid UploadedBy, DateTimeOffset UploadedAt, bool IsDuplicate);

public sealed record AttachmentContent(Stream Content, string ContentType, string FileName);

/// <summary>Images and scans of the paper prescription (US-08-05, US-08-06).</summary>
public sealed class AttachmentService(Db db, IFileStorage storage, IMalwareScanner scanner, ISettingsReader settings, IMedicalAccessLog accessLog, TimeProvider clock)
{
    private static readonly Error TooLarge = new("PRESCRIPTIONS.ATTACHMENT_TOO_LARGE", "The file is too large.", ErrorKind.PayloadTooLarge);
    private static readonly Error TypeNotAllowed = new("PRESCRIPTIONS.ATTACHMENT_TYPE_NOT_ALLOWED", "Only JPEG, PNG, PDF and HEIC files are allowed.", ErrorKind.UnsupportedMediaType);
    private static readonly Error LimitReached = new("PRESCRIPTIONS.ATTACHMENT_LIMIT_REACHED", "The prescription already has the maximum number of attachments.", ErrorKind.Unprocessable);
    private static readonly Error Locked = new("PRESCRIPTIONS.ATTACHMENT_LOCKED", "Attachments of a verified prescription cannot be removed.", ErrorKind.Conflict);
    private static readonly Error NotAvailable = new("PRESCRIPTIONS.ATTACHMENT_NOT_AVAILABLE", "The file cannot be opened because of its malware scan.", ErrorKind.Conflict);
    private static readonly Error StorageUnavailable = new("PRESCRIPTIONS.PROVIDER_UNAVAILABLE", "The file storage is not available. Please try again.", ErrorKind.Unavailable);

    /// <param name="content">The uploaded file; it must support reading from the start again.</param>
    public async Task<Result<AttachmentView>> AddAsync(BranchAccess access, Guid prescriptionId, Stream content, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(content);
        var organizationId = access.Actor.OrganizationId;
        var maxSizeMb = await settings.GetAsync(PharmacySettings.PrescriptionAttachmentMaxSizeMb, organizationId, access.BranchId, ct);
        var maxCount = await settings.GetAsync(PharmacySettings.PrescriptionAttachmentMaxCount, organizationId, access.BranchId, ct);

        var header = new byte[16];
        var read = await content.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        var type = FileValidator.Detect(FilePurpose.PrescriptionImage, header.AsSpan(0, read), content.Length, maxSizeMb * 1024L * 1024);
        if (!type.IsSuccess)
        {
            return Result<AttachmentView>.Failure(type.Error!.Code == "FILES.TOO_LARGE" ? TooLarge : TypeNotAllowed);
        }

        content.Position = 0;
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(content, ct));
        content.Position = 0;

        try
        {
            return await db.TransactAsync(async s =>
            {
                var prescription = await PrescriptionRecord.LockAsync(s, access, prescriptionId, ifMatch: null);
                var error = prescription.Error
                    ?? (!PrescriptionStatus.CanAttach(prescription.Value!.Status) ? PrescriptionErrors.InvalidStatus
                        : (await ListAsync(s, access, prescriptionId, scanner)).Count >= maxCount ? LimitReached : null);
                if (error is not null)
                {
                    return Result<AttachmentView>.Failure(error);
                }

                var id = Guid.CreateVersion7();
                content.Position = 0; // after a deadlock all of this runs again
                var fileId = await storage.SaveAsync(content, ct); // last, so a refusal stores nothing; a rollback leaves only an unused file
                await s.ExecuteAsync("""
                    INSERT INTO prescriptions.prescription_attachments (id, organization_id, branch_id, prescription_id, file_id, content_type, size_bytes, sha256, uploaded_by, uploaded_at, scan_status, scan_requested_at)
                    VALUES (@id, @o, @b, @p, @file, @type, @size, @hash, @u, @now, @scan, @requested)
                    """, ("id", id), ("o", organizationId), ("b", access.BranchId), ("p", prescriptionId), ("file", fileId), ("type", type.Value), ("size", content.Length), ("hash", hash),
                    ("u", access.Actor.UserId), ("now", clock.GetUtcNow()), ("scan", scanner.IsEnabled ? ScanStatus.Pending : ScanStatus.NotScanned), ("requested", scanner.IsEnabled ? clock.GetUtcNow() : null)); // scanned by AttachmentScanJob
                await SaveChangeAsync(s, access, prescriptionId, id, "PRESCRIPTIONS.ATTACHMENT_ADDED");
                return Result<AttachmentView>.Success((await ListAsync(s, access, prescriptionId, scanner)).Single(a => a.AttachmentId == id));
            }, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<AttachmentView>.Failure(StorageUnavailable);
        }
    }

    public async Task<Result<IReadOnlyList<AttachmentView>>> ListAsync(BranchAccess access, Guid prescriptionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        await using var s = await db.OpenAsync(ct);
        return await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM prescriptions.prescriptions WHERE organization_id = @o AND branch_id = @b AND id = @p)",
                ("o", access.Actor.OrganizationId), ("b", access.BranchId), ("p", prescriptionId))
            ? Result<IReadOnlyList<AttachmentView>>.Success(await ListAsync(s, access, prescriptionId, scanner))
            : Result<IReadOnlyList<AttachmentView>>.Failure(PrescriptionErrors.NotFound);
    }

    /// <summary>Opens a file. Every opening is audited, and logged as access to medical data when the prescription has a patient.</summary>
    public async Task<Result<AttachmentContent>> OpenAsync(BranchAccess access, Guid prescriptionId, Guid attachmentId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(access);
        var file = await db.TransactAsync(async s =>
        {
            var found = await s.FirstAsync("""
                SELECT a.file_id, a.content_type, a.scan_status, a.is_removed, p.number, p.patient_id
                FROM prescriptions.prescription_attachments a JOIN prescriptions.prescriptions p ON p.organization_id = a.organization_id AND p.id = a.prescription_id
                WHERE a.organization_id = @o AND a.branch_id = @b AND a.prescription_id = @p AND a.id = @id
                """, r => new StoredFile(r.Get<Guid>("file_id"), r.Get<string>("content_type")!, r.Get<string>("scan_status")!, r.Get<bool>("is_removed"), r.Get<string>("number")!, r.Get<Guid?>("patient_id")),
                ("o", access.Actor.OrganizationId), ("b", access.BranchId), ("p", prescriptionId), ("id", attachmentId));
            var error = found is null || (found.IsRemoved && !access.Actor.Can("audit.logs.read")) ? PrescriptionErrors.NotFound
                : !ScanStatus.IsUsable(ScanStatus.Current(found.ScanStatus, scanner.IsEnabled)) ? NotAvailable
                : await access.LogAsync(s, accessLog, found.PatientId);
            if (error is not null)
            {
                return Result<StoredFile>.Failure(error);
            }

            await s.AuditAsync(access.Actor, "PRESCRIPTIONS.ATTACHMENT_VIEWED", "Prescription", prescriptionId, after: new { attachmentId }, branchId: access.BranchId);
            return Result<StoredFile>.Success(found!);
        }, ct);
        if (!file.IsSuccess)
        {
            return Result<AttachmentContent>.Failure(file.Error!);
        }

        try
        {
            var (type, number) = (file.Value!.ContentType, file.Value.Number);
            return Result<AttachmentContent>.Success(new AttachmentContent(await storage.OpenReadAsync(file.Value.FileId, ct), type, $"{number}.{type.Split('/')[1]}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<AttachmentContent>.Failure(StorageUnavailable);
        }
    }

    /// <summary>Takes an attachment off a prescription that is not verified yet. The file stays stored (BR-08-016).</summary>
    public Task<Result> RemoveAsync(BranchAccess access, Guid prescriptionId, Guid attachmentId, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var prescription = await PrescriptionRecord.LockAsync(s, access, prescriptionId, ifMatch: null);
            var error = prescription.Error
                ?? (!PrescriptionStatus.CanAttach(prescription.Value!.Status) ? PrescriptionErrors.InvalidStatus
                    : prescription.Value.Status is not (PrescriptionStatus.Draft or PrescriptionStatus.PendingVerification) ? Locked : null);
            if (error is not null)
            {
                return Result.Failure(error);
            }

            if (await s.ExecuteAsync("UPDATE prescriptions.prescription_attachments SET is_removed = true WHERE organization_id = @o AND prescription_id = @p AND id = @id AND NOT is_removed",
                ("o", access.Actor.OrganizationId), ("p", prescriptionId), ("id", attachmentId)) == 0)
            {
                return Result.Failure(PrescriptionErrors.NotFound);
            }

            await SaveChangeAsync(s, access, prescriptionId, attachmentId, "PRESCRIPTIONS.ATTACHMENT_REMOVED");
            return Result.Success();
        }, ct);

    /// <summary>The attachments that are not removed, oldest first.</summary>
    internal static async Task<IReadOnlyList<AttachmentView>> ListAsync(DbSession s, BranchAccess access, Guid prescriptionId, IMalwareScanner scanner)
        => await s.QueryAsync("""
            SELECT *, count(*) OVER (PARTITION BY sha256) > 1 AS is_duplicate FROM prescriptions.prescription_attachments
            WHERE organization_id = @o AND prescription_id = @p AND NOT is_removed ORDER BY id
            """, r => Map(r, scanner.IsEnabled), ("o", access.Actor.OrganizationId), ("p", prescriptionId));

    /// <summary>Renews the ETag, so nobody verifies a prescription without having seen its current attachments.</summary>
    private async Task SaveChangeAsync(DbSession s, BranchAccess access, Guid prescriptionId, Guid attachmentId, string auditCode)
    {
        await s.ExecuteAsync("UPDATE prescriptions.prescriptions SET updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @p",
            ("now", clock.GetUtcNow()), ("u", access.Actor.UserId), ("o", access.Actor.OrganizationId), ("p", prescriptionId));
        await s.AuditAsync(access.Actor, auditCode, "Prescription", prescriptionId, after: new { attachmentId }, branchId: access.BranchId);
    }

    private sealed record StoredFile(Guid FileId, string ContentType, string ScanStatus, bool IsRemoved, string Number, Guid? PatientId);

    private static AttachmentView Map(NpgsqlDataReader r, bool scannerEnabled) => new(r.Get<Guid>("id"), r.Get<string>("content_type")!, r.Get<long>("size_bytes"), r.Get<string>("sha256")!,
        ScanStatus.Current(r.Get<string>("scan_status")!, scannerEnabled), r.Get<DateTimeOffset?>("scan_completed_at"), r.Get<Guid>("uploaded_by"), r.Get<DateTimeOffset>("uploaded_at"), r.Get<bool>("is_duplicate"));
}
