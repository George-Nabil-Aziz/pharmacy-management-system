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
    public const string InvalidAnalyticsParameter = "REPORTS.INVALID_ANALYTICS_PARAMETER";
    public const string ClassNotKnown = "REPORTS.CLASS_NOT_KNOWN";
    public const string UnsupportedFormat = "REPORTS.UNSUPPORTED_FORMAT";

    public static readonly Error Denied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to do this.", ErrorKind.Forbidden);
    public static readonly Error BranchDenied = new("IDENTITY.BRANCH_ACCESS_DENIED", "You do not have access to this branch.", ErrorKind.Forbidden);
    public static readonly Error AllBranchesDenied = new("IDENTITY.PERMISSION_DENIED", "Only users of all branches may see the figures of all branches.", ErrorKind.Forbidden);
    public static readonly Error TooLarge = new("REPORTS.RANGE_REQUIRES_EXPORT", "The report is too large to show or download at once. Ask for a background file, or choose a shorter period.", ErrorKind.Unprocessable);
    public static readonly Error PeriodTooLong = new("REPORTS.DATE_RANGE_TOO_LARGE", "A file covers at most five years.", ErrorKind.Unprocessable);
    public static readonly Error TooManyRows = new("REPORTS.EXPORT_ROW_LIMIT_EXCEEDED", "The report has more than 1,000,000 rows. Choose a shorter period.", ErrorKind.Unprocessable);
    public static readonly Error Timeout = new("REPORTS.QUERY_TIMEOUT", "The report took too long. Choose a shorter period.", ErrorKind.Unavailable);
}
