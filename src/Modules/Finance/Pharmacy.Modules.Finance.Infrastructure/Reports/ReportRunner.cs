using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>
/// What all reports share: period and presets, sorting, paging, totals over all rows, and the CSV file (US-09-01, US-09-18).
/// A report loads all its rows; that is one row for each date, medicine, batch or cash session of one branch.
/// </summary>
public sealed class ReportRunner(Db db, ISettingsReader settings, TimeProvider clock)
{
    /// <summary>FR-09-040. Larger files come with the background exports (US-09-19).</summary>
    public const int MaxCsvRows = 5000;

    /// <param name="branchId">Null for all branches; the report has checked that the user may see them.</param>
    /// <param name="wrong">Errors of the parameters that only this report has.</param>
    public async Task<IResult> RunAsync<TRow>(
        HttpContext http, Guid? branchId, ReportQuery query, ReportDefinition<TRow> report, IEnumerable<(string Field, string Code)> wrong,
        Func<ReportScope, CancellationToken, Task<ReportResult<TRow>>> load, CancellationToken ct)
        where TRow : class
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(load);
        var actor = http.Actor();
        var csv = query.Format == "csv";
        if (csv && !actor.Can("reports.export"))
        {
            return http.Problem(ReportErrors.ExportDenied);
        }

        var timeZone = actor.Branches.First(b => branchId is null || b.Id == branchId).TimeZone;
        var today = new BusinessCalendar(clock).BusinessDateNow(timeZone);
        var errors = wrong.ToList();
        var period = report.OfPeriod ? await PeriodAsync(actor, query, today, errors, ct) : new ReportPeriod(query.AsOf ?? today, query.AsOf ?? today);
        var paging = Paging.From(query.Page, query.PageSize);
        var sortBy = query.Sort is null ? null : report.Columns.FirstOrDefault(c => c.Key == query.Sort.TrimStart('-'));
        if (query.AsOf > today) errors.Add(("asOf", ReportErrors.FutureDate));
        if (!paging.IsSuccess) errors.Add(("page", ReportErrors.InvalidPagination));
        if (query.Sort is not null && sortBy is null) errors.Add(("sort", ReportErrors.InvalidPagination));
        if (query.Format is not (null or "json" or "csv")) errors.Add(("format", ReportErrors.UnsupportedFormat));
        if (errors.Count > 0)
        {
            return http.Problem(Errors.Validation([.. errors]));
        }

        if (period!.Days > ReportPeriod.MaxDays)
        {
            return http.Problem(ReportErrors.TooLarge);
        }

        var dataAsOf = clock.GetUtcNow();
        ReportResult<TRow> result;
        try
        {
            result = await load(new ReportScope(actor.OrganizationId, branchId, timeZone, today, period), ct);
        }
        catch (NpgsqlException ex) when (ex.InnerException is TimeoutException) // 30 seconds, the default of Npgsql, which also cancels the query
        {
            return http.Problem(ReportErrors.Timeout);
        }

        var rows = sortBy is null ? result.Rows : Sorted(result.Rows, sortBy, descending: query.Sort![0] == '-');
        if (csv)
        {
            var tooLarge = rows.Count > MaxCsvRows;
            await AuditAsync(http, actor, branchId, report.Name, rows.Count, tooLarge ? "TooManyRows" : "Completed", ct);
            return tooLarge ? http.Problem(ReportErrors.TooLarge)
                : Results.File(File(report.Columns, rows, result.TotalLines, arabic: query.Lang == "ar"), "text/csv; charset=utf-8", $"{report.Name}-{Iso(period.From)}-{Iso(period.To)}.csv");
        }

        var meta = new ReportMeta(report.Name, branchId, today, report.OfPeriod ? period.From : null, report.OfPeriod ? period.To : null, report.OfPeriod ? query.Preset : null, report.OfOneDay ? period.To : null, timeZone,
            await settings.GetAsync(PharmacySettings.Currency, actor.OrganizationId, branchId, ct), clock.GetUtcNow(), dataAsOf);
        var page = paging.Value!;
        return Results.Ok(new { meta, items = rows.Skip(page.Offset).Take(page.Size), totals = result.Totals, page = page.Number, pageSize = page.Size, totalCount = rows.Count });
    }

    /// <summary>VR-09-001, VR-09-002, VR-09-005.</summary>
    private async Task<ReportPeriod?> PeriodAsync(Actor actor, ReportQuery query, DateOnly today, List<(string, string)> errors, CancellationToken ct)
    {
        if (query.Preset is { } preset)
        {
            var weekStart = await settings.GetAsync(PharmacySettings.ReportWeekStartDay, actor.OrganizationId, null, ct);
            var period = ReportPeriod.Of(preset, today, Enum.Parse<DayOfWeek>(weekStart));
            if (period is null || query.From is not null || query.To is not null)
            {
                errors.Add(("preset", ReportErrors.InvalidPreset));
            }

            return period;
        }

        if (query.From is not { } from || query.To is not { } to || from > to)
        {
            errors.Add(("from", ReportErrors.InvalidDateRange));
            return null;
        }

        if (to > today)
        {
            errors.Add(("to", ReportErrors.FutureDate));
        }

        return new ReportPeriod(from, to);
    }

    /// <summary>Rows with the same value keep the order of the report.</summary>
    private static List<TRow> Sorted<TRow>(IReadOnlyList<TRow> rows, ReportColumn<TRow> column, bool descending)
    {
        var comparer = Comparer<object?>.Create((a, b) => a is string x && b is string y ? StringComparer.OrdinalIgnoreCase.Compare(x, y) : Comparer<object?>.Default.Compare(a, b));
        return [.. descending ? rows.OrderByDescending(column.Value, comparer) : rows.OrderBy(column.Value, comparer)];
    }

    /// <summary>With a byte order mark, so that Excel reads the Arabic text (FR-09-041).</summary>
    private static byte[] File<TRow>(IReadOnlyList<ReportColumn<TRow>> columns, IReadOnlyList<TRow> rows, IReadOnlyList<TotalLine<TRow>> totals, bool arabic)
    {
        var shown = columns.Where(c => !c.SortOnly).ToList();
        var csv = new StringBuilder(Csv.Line([.. shown.Select(c => arabic ? c.Ar : c.En)]));
        foreach (var row in rows)
        {
            csv.Append(Csv.Line([.. shown.Select(c => c.Value(row))]));
        }

        foreach (var line in totals)
        {
            csv.Append(Csv.Line([arabic ? line.Ar : line.En, .. shown.Skip(1).Select(c => c.Value(line.Cells))]));
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv.ToString())];
    }

    /// <summary>FR-09-042. The file is sent only when the entry is written.</summary>
    private Task<Result> AuditAsync(HttpContext http, Actor actor, Guid? branchId, string report, int rowCount, string outcome, CancellationToken ct)
        => db.TransactAsync(async s =>
        {
            var parameters = http.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString());
            await s.AuditAsync(actor, "FINANCE.REPORT_EXPORTED", "Report", Guid.CreateVersion7(), after: new { report, parameters, format = "csv", rowCount, outcome }, branchId: branchId);
            return Result.Success();
        }, ct);

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
