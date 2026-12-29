using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;

namespace Pharmacy.Modules.Catalog.Infrastructure.Endpoints;

public sealed record ClassificationRequest(string? PrescriptionClass, string? Reason);

public sealed record DeactivationRequest(string? Reason, bool AcknowledgeStock);

/// <summary>Medicine master data, list, search and status (US-03-04, US-03-05, US-03-09 … US-03-12).</summary>
public static class MedicineEndpoints
{
    internal const string Path = "/api/v1/catalog/medicines";

    public static IEndpointRouteBuilder MapMedicineEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Path + "/{id:guid}", async (Guid id, HttpContext http, MedicineService service, CancellationToken ct)
            => http.Reply(await service.GetAsync(http.Actor(), id, ct), m => m.Etag)).RequirePermission("catalog.medicines.read");

        app.MapGet(Path, async ([AsParameters] MedicineFilter filter, HttpContext http, MedicineList list, CancellationToken ct) =>
        {
            var page = await list.ListAsync(http.Actor(), filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission("catalog.medicines.read");

        // POST, because it is recorded and may start a job.
        app.MapPost(Path + "/export", async (string? format, [AsParameters] MedicineFilter filter, HttpContext http, MedicineExport export, CancellationToken ct) =>
        {
            var made = await export.ExportAsync(http.Actor(), filter, format, ct);
            return !made.IsSuccess ? http.Problem(made.Error!)
                : made.Value!.File is { } file ? Results.File(file, MedicineFile.ContentType, MedicineFile.FileName)
                : Results.Accepted($"/api/v1/exports/{made.Value.Queued!.Id}", made.Value.Queued);
        }).RequirePermission("catalog.medicines.export");

        app.MapGet(Path + "/search", async (string? q, Guid? branchId, int? limit, bool? includeInactive, HttpContext http, MedicineSearch search, CancellationToken ct) =>
        {
            var found = await search.SearchAsync(http.Actor(), q, branchId, limit, includeInactive ?? false, ct);
            return found.IsSuccess ? Results.Ok(new { items = found.Value }) : http.Problem(found.Error!);
        }).RequirePermission("catalog.medicines.read");

        app.MapPost(Path, async (NewMedicineInput input, HttpContext http, MedicineService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), input, ct), m => $"{Path}/{m.Id}", m => m.Etag)).RequirePermission("catalog.medicines.create");

        app.MapPut(Path + "/{id:guid}", async (Guid id, MedicineInput input, HttpContext http, MedicineService service, CancellationToken ct)
            => http.Reply(await service.UpdateAsync(http.Actor(), id, input, http.IfMatch(), ct), m => m.Etag)).RequirePermission("catalog.medicines.update");

        app.MapPut(Path + "/{id:guid}/ingredients", async (Guid id, IReadOnlyList<IngredientInput> rows, HttpContext http, MedicineService service, CancellationToken ct)
            => http.Reply(await service.SetIngredientsAsync(http.Actor(), id, rows, http.IfMatch(), ct), m => m.Etag)).RequirePermission("catalog.medicines.update");

        app.MapPut(Path + "/{id:guid}/classification", async (Guid id, ClassificationRequest body, HttpContext http, MedicineService service, CancellationToken ct)
            => http.Reply(await service.ClassifyAsync(http.Actor(), id, body.PrescriptionClass, body.Reason, http.IfMatch(), ct), m => m.Etag)).RequirePermission("catalog.medicines.classify");

        app.MapPost(Path + "/{id:guid}/deactivate", async (Guid id, DeactivationRequest body, HttpContext http, MedicineLifecycleService service, CancellationToken ct)
            => http.Reply(await service.DeactivateAsync(http.Actor(), id, body.Reason, body.AcknowledgeStock, ct), m => m.Etag)).RequirePermission("catalog.medicines.deactivate");

        app.MapPost(Path + "/{id:guid}/reactivate", async (Guid id, HttpContext http, MedicineLifecycleService service, CancellationToken ct)
            => http.Reply(await service.ReactivateAsync(http.Actor(), id, ct), m => m.Etag)).RequirePermission("catalog.medicines.deactivate");

        app.MapDelete(Path + "/{id:guid}", async (Guid id, HttpContext http, MedicineLifecycleService service, CancellationToken ct)
            => http.Reply(await service.DeleteAsync(http.Actor(), id, ct))).RequirePermission("catalog.medicines.deactivate");
        return app;
    }
}
