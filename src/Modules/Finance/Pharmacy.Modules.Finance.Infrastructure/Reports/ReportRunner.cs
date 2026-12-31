using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Finance.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Finance.Infrastructure.Reports;

/// <summary>
/// What all reports share: period and presets, sorting, paging, totals over all rows, and the lines of the CSV file (US-09-01, US-09-18).
/// A report loads all its rows; that is one row for each date, medicine, batch, document line or cash session of one branch.
/// </summary>
public sealed class ReportRunner(ISettingsReader settings, TimeProvider clock)
{
    /// <summary>FR-09-040. Larger files are made in the background (US-09-19).</summary>
    public const int MaxCsvRows = 5000;

    /// <summary>VR-09-011.</summary>
    public const int MaxBackgroundRows = 1_000_000;

    /// <summary>Older dates are typing errors, and there are no dates before the year 1 to compare with.</summary>
    private static readonly DateOnly Earliest = new(2000, 1, 1);

    public async Task<Result<LoadedReport>> LoadAsync<TRow>(ReportCall call, ReportDefinition<TRow> report, Func<ReportScope, CancellationToken, Task<ReportResult<TRow>>> load, CancellationToken ct)
        where TRow : class
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(load);
        var actor = call.Actor;
        var timeZone = actor.Branches.First(b => call.BranchId is null || b.Id == call.BranchId).TimeZone;
        var today = new BusinessCalendar(clock).BusinessDateNow(timeZone);
        var asOf = report.OfOneDay ? call.Date("asOf") : null;
        var period = report.OfPeriod ? await PeriodAsync(call, today, ct) : new ReportPeriod(asOf ?? today, asOf ?? today);
        var paging = Paging.From(call.Number("page", ReportErrors.InvalidPagination), call.Number("pageSize", ReportErrors.InvalidPagination));
        var sort = call.Text("sort");
        var sortBy = sort is null ? null : report.Columns.FirstOrDefault(c => c.Key == sort.TrimStart('-'));
        if (asOf > today) call.Errors.Add(("asOf", ReportErrors.FutureDate));
        if (!paging.IsSuccess) call.Errors.Add(("page", ReportErrors.InvalidPagination));
        if (sort is not null && sortBy is null) call.Errors.Add(("sort", ReportErrors.InvalidPagination));
        if (call.Text("format") is not (null or "json" or "csv")) call.Errors.Add(("format", ReportErrors.UnsupportedFormat));
        if (call.Errors.Count > 0)
        {
            return Result<LoadedReport>.Failure(Errors.Validation([.. call.Errors]));
        }

        if (period!.Days > (call.Mode == ReportMode.Interactive ? ReportPeriod.MaxDays : ReportPeriod.MaxExportDays))
        {
            return Result<LoadedReport>.Failure(call.Mode == ReportMode.Interactive ? ReportErrors.TooLarge : ReportErrors.PeriodTooLong);
        }

        if (call.Mode == ReportMode.Check)
        {
            return Result<LoadedReport>.Success(new LoadedReport(report.Name, period, 0, () => new { }, (_, _) => Task.CompletedTask));
        }

        var dataAsOf = clock.GetUtcNow();
        ReportResult<TRow> result;
        try
        {
            result = await load(new ReportScope(actor.OrganizationId, call.BranchId, timeZone, today, period), ct);
        }
        catch (NpgsqlException ex) when (ex.InnerException is TimeoutException && call.Mode == ReportMode.Interactive) // 30 seconds, the default of Npgsql, which also cancels the query
        {
            return Result<LoadedReport>.Failure(ReportErrors.Timeout);
        }

        if (result.Rows.Count > MaxBackgroundRows)
        {
            return Result<LoadedReport>.Failure(ReportErrors.TooManyRows);
        }

        var rows = sortBy is null ? result.Rows : Sorted(result.Rows, sortBy, descending: sort![0] == '-');
        var meta = new ReportMeta(report.Name, call.BranchId, today, report.OfPeriod ? period.From : null, report.OfPeriod ? period.To : null, report.OfPeriod ? call.Text("preset") : null, report.OfOneDay ? period.To : null, timeZone,
            await settings.GetAsync(PharmacySettings.Currency, actor.OrganizationId, call.BranchId, ct), clock.GetUtcNow(), dataAsOf);
        var page = paging.Value!;
        return Result<LoadedReport>.Success(new LoadedReport(report.Name, period, rows.Count,
            () => new { meta, items = rows.Skip(page.Offset).Take(page.Size), totals = result.Totals, page = page.Number, pageSize = page.Size, totalCount = rows.Count },
            (output, arabic) => WriteAsync(output, report.Columns, rows, result.TotalLines, arabic ? result.Note?.Ar : result.Note?.En, arabic)));
    }

    /// <summary>VR-09-001, VR-09-002, VR-09-005.</summary>
    private async Task<ReportPeriod?> PeriodAsync(ReportCall call, DateOnly today, CancellationToken ct)
    {
        if (call.Text("preset") is { } preset)
        {
            var weekStart = await settings.GetAsync(PharmacySettings.ReportWeekStartDay, call.Actor.OrganizationId, null, ct);
            var period = ReportPeriod.Of(preset, today, Enum.Parse<DayOfWeek>(weekStart));
            if (period is null || call.Text("from") is not null || call.Text("to") is not null)
            {
                call.Errors.Add(("preset", ReportErrors.InvalidPreset));
            }

            return period;
        }

        if (call.Date("from") is not { } from || call.Date("to") is not { } to || from > to || from < Earliest)
        {
            call.Errors.Add(("from", ReportErrors.InvalidDateRange));
            return null;
        }

        if (to > today)
        {
            call.Errors.Add(("to", ReportErrors.FutureDate));
        }

        return new ReportPeriod(from, to);
    }

    /// <summary>Rows with the same value keep the order of the report.</summary>
    private static List<TRow> Sorted<TRow>(IReadOnlyList<TRow> rows, ReportColumn<TRow> column, bool descending)
    {
        var comparer = Comparer<object?>.Create((a, b) => a is string x && b is string y ? StringComparer.OrdinalIgnoreCase.Compare(x, y) : Comparer<object?>.Default.Compare(a, b));
        return [.. descending ? rows.OrderByDescending(column.Value, comparer) : rows.OrderBy(column.Value, comparer)];
    }

    private static async Task WriteAsync<TRow>(Stream output, IReadOnlyList<ReportColumn<TRow>> columns, IReadOnlyList<TRow> rows, IReadOnlyList<TotalLine<TRow>> totals, string? note, bool arabic)
    {
        var shown = columns.Where(c => !c.SortOnly).ToList();
        await using var csv = new CsvLines(output);
        await csv.WriteAsync([.. shown.Select(c => arabic ? c.Ar : c.En)]);
        foreach (var row in rows)
        {
            await csv.WriteAsync([.. shown.Select(c => c.Value(row))]);
        }

        foreach (var line in totals)
        {
            await csv.WriteAsync([arabic ? line.Ar : line.En, .. shown.Skip(1).Select(c => c.Value(line.Cells))]);
        }

        if (note is not null)
        {
            await csv.WriteAsync(note);
        }
    }
}
