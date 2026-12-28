using System.Text;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Infrastructure.Files;

public enum FilePurpose
{
    /// <summary>Prescription image or scan (JPEG, PNG, PDF, HEIC; the size limit is a setting).</summary>
    PrescriptionImage,

    /// <summary>Supplier invoice, purchase document or receipt of an expense (JPEG, PNG, PDF; up to 10 MB).</summary>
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
    private static readonly HashSet<string> HeicBrands = ["heic", "heix", "heim", "heis", "hevc", "hevx", "mif1", "msf1"];
    private static readonly Error TypeNotAllowed = new("FILES.TYPE_NOT_ALLOWED", "This file type is not allowed.", ErrorKind.Validation);

    public static Result Validate(FilePurpose purpose, string contentType, ReadOnlySpan<byte> header, long length)
    {
        var (maxBytes, allowed) = Rules(purpose);
        if (CheckSize(length, maxBytes) is { } error)
        {
            return Result.Failure(error);
        }

        var type = contentType.Trim().ToLowerInvariant();
        return !allowed.Contains(type) ? Result.Failure(TypeNotAllowed)
            : MatchesSignature(type, header) ? Result.Success()
            : Result.Failure(new Error("FILES.CONTENT_MISMATCH", "The file content does not match its declared type.", ErrorKind.Validation));
    }

    /// <summary>
    /// Finds the type from the content alone, for uploads whose declared type is not reliable: browsers often send HEIC
    /// photos without one. The returned type is the one to store and to serve.
    /// </summary>
    public static Result<string> Detect(FilePurpose purpose, ReadOnlySpan<byte> header, long length, long maxBytes)
    {
        if (CheckSize(length, maxBytes) is { } error)
        {
            return Result<string>.Failure(error);
        }

        foreach (var type in Rules(purpose).Allowed)
        {
            if (MatchesSignature(type, header))
            {
                return Result<string>.Success(type);
            }
        }

        return Result<string>.Failure(TypeNotAllowed);
    }

    private static Error? CheckSize(long length, long maxBytes)
        => length <= 0 ? new Error("FILES.EMPTY", "The file is empty.", ErrorKind.Validation)
            : length > maxBytes ? new Error("FILES.TOO_LARGE", $"The file is larger than {maxBytes / (1024 * 1024)} MB.", ErrorKind.Validation)
            : null;

    private static (long MaxBytes, HashSet<string> Allowed) Rules(FilePurpose purpose) => purpose switch
    {
        FilePurpose.ImportFile => (TwentyMegabytes, ["text/csv", Xlsx]),
        FilePurpose.PrescriptionImage => (TenMegabytes, ["image/jpeg", "image/png", "application/pdf", "image/heic"]),
        _ => (TenMegabytes, ["image/jpeg", "image/png", "application/pdf"]),
    };

    private static bool MatchesSignature(string type, ReadOnlySpan<byte> header) => type switch
    {
        "image/jpeg" => header.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
        "image/png" => header.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
        "application/pdf" => header.StartsWith("%PDF-"u8),
        "image/heic" => header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8) && HeicBrands.Contains(Encoding.ASCII.GetString(header[8..12])),
        Xlsx => header.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }),
        "text/csv" => !header.Contains((byte)0), // plain text: no binary NUL bytes
        _ => false,
    };
}
