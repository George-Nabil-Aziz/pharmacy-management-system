using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Prescriptions.Infrastructure.Registration;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Endpoints;

/// <summary>Prescriptions and their items (SPEC-08 §10). Every change needs the ETag of the prescription and renews it.</summary>
internal static class PrescriptionEndpoints
{
    public const string Read = "prescriptions.prescriptions.read";
    public const string Create = "prescriptions.prescriptions.create";

    public static IEndpointRouteBuilder MapPrescriptionEndpoints(this IEndpointRouteBuilder app)
    {
        var prescriptions = app.MapGroup("/api/v1/branches/{branchId}/prescriptions");

        prescriptions.MapPost("", async (Guid branchId, PrescriptionInput body, HttpContext http, PrescriptionService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(BranchAccess.Of(http, branchId), body, http.IdempotentRequest(), ct), p => $"/api/v1/branches/{branchId}/prescriptions/{p.Id}", p => p.ETag))
            .RequirePermission(Create).RequireIdempotencyKey();

        prescriptions.MapGet("{prescriptionId:guid}", async (Guid branchId, Guid prescriptionId, HttpContext http, PrescriptionReader reader, CancellationToken ct)
            => http.Reply(await reader.GetAsync(BranchAccess.Of(http, branchId), prescriptionId, ct), p => p.ETag)).RequirePermission(Read);

        prescriptions.MapPatch("{prescriptionId:guid}", async (Guid branchId, Guid prescriptionId, JsonObject body, HttpContext http, PrescriptionService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(BranchAccess.Of(http, branchId), prescriptionId, body, etag, ct), p => p.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Create);

        prescriptions.MapPost("{prescriptionId:guid}/items", async (Guid branchId, Guid prescriptionId, ItemInput body, HttpContext http, PrescriptionItemService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.ReplyCreated(await service.AddAsync(BranchAccess.Of(http, branchId), prescriptionId, body, etag, ct), _ => $"/api/v1/branches/{branchId}/prescriptions/{prescriptionId}", i => i.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Create);

        prescriptions.MapPatch("{prescriptionId:guid}/items/{itemId:guid}", async (Guid branchId, Guid prescriptionId, Guid itemId, JsonObject body, HttpContext http, PrescriptionItemService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(BranchAccess.Of(http, branchId), prescriptionId, itemId, body, etag, ct), i => i.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Create);

        prescriptions.MapDelete("{prescriptionId:guid}/items/{itemId:guid}", async (Guid branchId, Guid prescriptionId, Guid itemId, HttpContext http, PrescriptionItemService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.RemoveAsync(BranchAccess.Of(http, branchId), prescriptionId, itemId, etag, ct), i => i.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Create);

        return app;
    }
}
