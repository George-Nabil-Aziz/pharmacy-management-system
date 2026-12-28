using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Catalog.Infrastructure.Import;

namespace Pharmacy.Modules.Catalog.Infrastructure.Endpoints;

/// <summary>Medicines from a file: template, preview, import and report (US-03-14, US-03-15).</summary>
public static class ImportEndpoints
{
    private const string Path = "/api/v1/catalog/imports";
    private const string Import = "catalog.medicines.import";
    private const string CsvType = "text/csv; charset=utf-8";

    public static IEndpointRouteBuilder MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        // The mark at the start makes Excel read the file as UTF-8.
        app.MapGet(Path + "/template", (string? format, HttpContext http) => format is null or "csv"
            ? Results.File([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(ImportFile.Template)], CsvType, "medicines.csv")
            : http.Problem(Errors.Validation(("format", "COMMON.INVALID_ENUM")))).RequirePermission(Import);

        app.MapPost(Path, (HttpContext http, MedicineImport import, CancellationToken ct) => ImportAsync(http, import, ct))
            .RequirePermission(Import).RequireIdempotencyKey().LimitPerUserAndHour("MedicineFilesPerUserPerHour", 60);

        app.MapGet(Path + "/{jobId:guid}", async (Guid jobId, HttpContext http, ImportReports reports, CancellationToken ct)
            => http.Reply(await reports.GetAsync(http.Actor(), jobId, ct))).RequirePermission(Import);

        app.MapGet(Path + "/{jobId:guid}/rows", async (Guid jobId, string? outcome, bool? unitPriceStays, int? page, int? pageSize, HttpContext http, ImportReports reports, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            if (!paging.IsSuccess)
            {
                return http.Problem(paging.Error!);
            }

            var rows = await reports.RowsAsync(http.Actor(), jobId, outcome, unitPriceStays == true, paging.Value!, ct);
            return rows.IsSuccess ? rows.Value!.ToResult() : http.Problem(rows.Error!);
        }).RequirePermission(Import);

        app.MapGet(Path + "/{jobId:guid}/report", async (Guid jobId, HttpContext http, ImportReports reports, CancellationToken ct) =>
        {
            var file = await reports.FileAsync(http.Actor(), jobId, code => ServerTexts.Message(http, new Error(code, code, ErrorKind.Validation)), ct);
            return file.IsSuccess ? Results.File(file.Value!, CsvType, "import-report.csv") : http.Problem(file.Error!);
        }).RequirePermission(Import);
        return app;
    }

    private static async Task<IResult> ImportAsync(HttpContext http, MedicineImport import, CancellationToken ct)
    {
        var (file, refusal) = await CsvUpload.ReadAsync(http.Request, ImportFile.Required, ImportFile.Optional, ImportFile.MaxBytes, ImportFile.MaxRows, ct);
        if (file is not null && !file.Has("barcodes") && !file.Has("code"))
        {
            refusal = new CsvRefusal(CsvProblem.MissingColumn, "barcodes");
        }

        if (refusal is not null)
        {
            return http.Problem(ImportFile.Refusal(refusal));
        }

        var options = ImportOptions.From(http.Request.Form);
        if (!options.IsSuccess)
        {
            return http.Problem(options.Error!);
        }

        var request = http.IdempotentRequest() with { Hash = await HashAsync(http.Request.Form.Files.GetFile("file")!, options.Value!, ct) };
        var result = await import.RunAsync(http.Actor(), file!, options.Value!, request, ct);
        http.IdempotentRequest().Replayed = request.Replayed;
        if (!result.IsSuccess)
        {
            return http.Problem(result.Error!);
        }

        var job = result.Value!;
        return job.FailureCode is null
            ? Results.Accepted($"{Path}/{job.Id}", job)
            : http.Problem(CatalogErrors.ImportHasErrors with { Extensions = new Dictionary<string, object?> { ["jobId"] = job.Id } });
    }

    /// <summary>A browser separates the parts of an upload with another text each time, so the hash of the whole body would differ for the same file.</summary>
    private static async Task<byte[]> HashAsync(IFormFile file, ImportOptions options, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{options}\n{file.FileName}\n{Convert.ToHexString(await SHA256.HashDataAsync(stream, ct))}"));
    }
}
