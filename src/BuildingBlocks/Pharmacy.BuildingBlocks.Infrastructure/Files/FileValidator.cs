using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Infrastructure.Files;

public enum FilePurpose
{
    /// <summary>Prescription image or scan (JPEG, PNG, PDF; up to 10 MB).</summary>
    PrescriptionImage,

    /// <summary>Supplier invoice or purchase document (JPEG, PNG, PDF; up to 10 MB).</summary>
    SupplierDocument,

    /// <summary>Catalog or opening-balance import (CSV, XLSX; up to 20 MB).</summary>
    ImportFile,
}

/// <summary>
/// Allow-list validation for uploads (ADR-006, SEC-I-06): size limit per purpose, declared content type on the list,
/// and the first bytes of the file must really be that type, so an executable labelled image/png is refused.
/// </summary>
public static class FileValidator
{
    private const long TenMegabytes = 10L * 1024 * 1024;
    private const long TwentyMegabytes = 20L * 1024 * 1024;
    private const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public static Result Validate(FilePurpose purpose, string contentType, ReadOnlySpan<byte> header, long length)
    {
        var (maxBytes, allowed) = Rules(purpose);

        if (length <= 0)
        {
            return Fail("FILES.EMPTY", "The file is empty.", ErrorKind.Validation);
        }

        if (length > maxBytes)
        {
            return Fail("FILES.TOO_LARGE", $"The file is larger than {maxBytes / (1024 * 1024)} MB.", ErrorKind.Validation);
        }

        var type = contentType.Trim().ToLowerInvariant();
        if (!allowed.Contains(type))
        {
            return Fail("FILES.TYPE_NOT_ALLOWED", "This file type is not allowed.", ErrorKind.Validation);
        }

        return MatchesSignature(type, header)
            ? Result.Success()
            : Fail("FILES.CONTENT_MISMATCH", "The file content does not match its declared type.", ErrorKind.Validation);
    }

    private static (long MaxBytes, HashSet<string> Allowed) Rules(FilePurpose purpose) => purpose switch
    {
        FilePurpose.ImportFile => (TwentyMegabytes, ["text/csv", Xlsx]),
        _ => (TenMegabytes, ["image/jpeg", "image/png", "application/pdf"]),
    };

    private static bool MatchesSignature(string type, ReadOnlySpan<byte> header) => type switch
    {
        "image/jpeg" => header.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
        "image/png" => header.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
        "application/pdf" => header.StartsWith("%PDF-"u8),
        Xlsx => header.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }),
        "text/csv" => !header.Contains((byte)0), // plain text: no binary NUL bytes
        _ => false,
    };

    private static Result Fail(string code, string message, ErrorKind kind) => Result.Failure(new Error(code, message, kind));
}
