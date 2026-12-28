using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Infrastructure.Exports;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <summary>
/// The background exports of the signed-in user, of every kind. The module of the kind asks for the file with an endpoint of its own.
/// Which permission is needed depends on the kind, so the service checks it (<see cref="IFileExportKind.Check"/>).
/// </summary>
internal static class ExportEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var exports = app.MapGroup("/api/v1/exports");
        exports.MapGet("", async (HttpContext http, FileExports files) => Results.Ok(new { items = await files.ListAsync(http.Actor(), http.RequestAborted) })).RequireSignedIn();
        exports.MapGet("/{id}", async (Guid id, HttpContext http, FileExports files) => http.Reply(await files.GetAsync(http.Actor(), id, http.RequestAborted))).RequireSignedIn();
        exports.MapGet("/{id}/file", async (Guid id, HttpContext http, FileExports files) =>
        {
            var file = await files.OpenAsync(http.Actor(), id, http.RequestAborted);
            return file.IsSuccess ? Results.Stream(file.Value.Content, file.Value.Export.ContentType, file.Value.Export.FileName) : http.Problem(file.Error!);
        }).RequireSignedIn();
    }
}
