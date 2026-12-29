using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Catalog.Infrastructure.Medicines;

namespace Pharmacy.Modules.Catalog.Infrastructure.Endpoints;

/// <summary>Barcodes of a medicine and barcode lookup (US-03-06, US-03-17).</summary>
public static class BarcodeEndpoints
{
    public static IEndpointRouteBuilder MapBarcodeEndpoints(this IEndpointRouteBuilder app)
    {
        const string path = MedicineEndpoints.Path + "/{id:guid}/barcodes";

        app.MapGet(MedicineEndpoints.Path + "/by-barcode/{code}", async (string code, HttpContext http, BarcodeService service, CancellationToken ct)
            => http.Reply(await service.FindMedicineAsync(http.Actor(), code, ct), m => m.Etag)).RequirePermission("catalog.medicines.read");

        app.MapPost(path, async (Guid id, BarcodeInput input, HttpContext http, BarcodeService service, CancellationToken ct)
            => http.ReplyCreated(await service.AddAsync(http.Actor(), id, input, ct), _ => $"{MedicineEndpoints.Path}/{id}")).RequirePermission("catalog.medicines.update");

        app.MapPost(path + "/generate", async (Guid id, HttpContext http, BarcodeService service, CancellationToken ct)
            => http.ReplyCreated(await service.GenerateAsync(http.Actor(), id, ct), _ => $"{MedicineEndpoints.Path}/{id}")).RequirePermission("catalog.medicines.update");

        app.MapPut(path + "/{barcodeId:guid}/primary", async (Guid id, Guid barcodeId, HttpContext http, BarcodeService service, CancellationToken ct)
            => http.Reply(await service.SetPrimaryAsync(http.Actor(), id, barcodeId, ct), m => m.Etag)).RequirePermission("catalog.medicines.update");

        app.MapDelete(path + "/{barcodeId:guid}", async (Guid id, Guid barcodeId, HttpContext http, BarcodeService service, CancellationToken ct)
            => http.Reply(await service.RemoveAsync(http.Actor(), id, barcodeId, ct))).RequirePermission("catalog.medicines.update");
        return app;
    }
}
