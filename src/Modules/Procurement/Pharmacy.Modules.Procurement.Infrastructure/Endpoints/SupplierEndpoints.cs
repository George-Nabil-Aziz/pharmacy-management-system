using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Endpoints;

public sealed record ReasonRequest(string? Reason);

/// <summary>Suppliers and contacts (SPEC-05 §10.1).</summary>
public static class SupplierEndpoints
{
    private const string Read = "procurement.suppliers.read";
    private const string Manage = "procurement.suppliers.manage";

    public static IEndpointRouteBuilder MapSupplierEndpoints(this IEndpointRouteBuilder app)
    {
        var suppliers = app.MapGroup("/api/v1/suppliers");

        suppliers.MapGet("", async (string? search, string? status, string? sort, int? page, int? pageSize, HttpContext http, SupplierService service, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            if (!paging.IsSuccess)
            {
                return http.Problem(paging.Error!);
            }

            var result = await service.ListAsync(http.Actor(), search, status, sort, paging.Value!, ct);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission(Read);

        suppliers.MapGet("{supplierId:guid}", async (Guid supplierId, HttpContext http, SupplierService service, CancellationToken ct)
            => http.Reply(await service.GetAsync(http.Actor(), supplierId, ct), s => s.ETag)).RequirePermission(Read);

        suppliers.MapPost("", async (SupplierInput body, HttpContext http, SupplierService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), body, ct), s => $"/api/v1/suppliers/{s.Id}", s => s.ETag)).RequirePermission(Manage);

        suppliers.MapPut("{supplierId:guid}", async (Guid supplierId, SupplierInput body, HttpContext http, SupplierService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(http.Actor(), supplierId, body, etag, ct), s => s.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Manage);

        suppliers.MapPost("{supplierId:guid}/deactivate", async (Guid supplierId, ReasonRequest body, HttpContext http, SupplierService service, CancellationToken ct)
            => http.Reply(await service.SetActiveAsync(http.Actor(), supplierId, false, body.Reason, ct), s => s.ETag)).RequirePermission(Manage);

        suppliers.MapPost("{supplierId:guid}/reactivate", async (Guid supplierId, ReasonRequest body, HttpContext http, SupplierService service, CancellationToken ct)
            => http.Reply(await service.SetActiveAsync(http.Actor(), supplierId, true, body.Reason, ct), s => s.ETag)).RequirePermission(Manage);

        // Suppliers are never deleted (BR-05-003); without this route the default-deny answer would be 403 instead of 405.
        suppliers.MapDelete("{supplierId:guid}", () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed)).RequirePermission(Manage);

        suppliers.MapPost("{supplierId:guid}/contacts", async (Guid supplierId, SupplierContactInput body, HttpContext http, SupplierContactService service, CancellationToken ct)
            => http.ReplyCreated(await service.AddAsync(http.Actor(), supplierId, body, ct), _ => $"/api/v1/suppliers/{supplierId}", c => c.ETag)).RequirePermission(Manage);

        suppliers.MapPut("{supplierId:guid}/contacts/{contactId:guid}", async (Guid supplierId, Guid contactId, SupplierContactInput body, HttpContext http, SupplierContactService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(http.Actor(), supplierId, contactId, body, etag, ct), c => c.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Manage);

        suppliers.MapDelete("{supplierId:guid}/contacts/{contactId:guid}", async (Guid supplierId, Guid contactId, HttpContext http, SupplierContactService service, CancellationToken ct)
            => http.Reply(await service.RemoveAsync(http.Actor(), supplierId, contactId, ct))).RequirePermission(Manage);

        return app;
    }
}
