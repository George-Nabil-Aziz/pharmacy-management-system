using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>Errors of reports (SPEC-09 §12). Wrong parameters are field errors, as in every module.</summary>
internal static class ReportErrors
{
    public const string InvalidDateRange = "REPORTS.INVALID_DATE_RANGE";
    public const string FutureDate = "REPORTS.FUTURE_DATE_NOT_ALLOWED";
    public const string InvalidPreset = "REPORTS.INVALID_PRESET";
    public const string InvalidPagination = "REPORTS.INVALID_PAGINATION";
    public const string InvalidGroupBy = "REPORTS.INVALID_GROUP_BY";
    public const string InvalidExpiryWindow = "REPORTS.INVALID_EXPIRY_WINDOW";
    public const string UnsupportedFormat = "REPORTS.UNSUPPORTED_FORMAT";

    public static readonly Error ExportDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to export reports.", ErrorKind.Forbidden);
    public static readonly Error AllBranchesDenied = new("IDENTITY.PERMISSION_DENIED", "Only users of all branches may see the figures of all branches.", ErrorKind.Forbidden);
    public static readonly Error TooLarge = new("REPORTS.RANGE_REQUIRES_EXPORT", "The report is too large. Choose a shorter period.", ErrorKind.Unprocessable);
    public static readonly Error Timeout = new("REPORTS.QUERY_TIMEOUT", "The report took too long. Choose a shorter period.", ErrorKind.Unavailable);
}
