using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Prescriptions.Infrastructure.Prescribers;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Endpoints;

/// <summary>Prescribers (SPEC-08 §10): organization-level master data without patient data.</summary>
internal static class PrescriberEndpoints
{
    private const string Manage = "prescriptions.prescribers.manage";

    public static IEndpointRouteBuilder MapPrescriberEndpoints(this IEndpointRouteBuilder app)
    {
        var prescribers = app.MapGroup("/api/v1/prescribers");

        prescribers.MapGet("", async (string? q, bool? includeInactive, int? page, int? pageSize, HttpContext http, PrescriberService service, CancellationToken ct) =>
        {
            var paging = Paging.From(page, Math.Min(pageSize ?? PrescriberService.MaxResults, PrescriberService.MaxResults));
            return paging.IsSuccess ? (await service.SearchAsync(http.Actor(), q, includeInactive ?? false, paging.Value!, ct)).ToResult() : http.Problem(paging.Error!);
        }).RequirePermission(PrescriptionEndpoints.Read);

        prescribers.MapPost("", async (PrescriberInput body, HttpContext http, PrescriberService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), body, ct), p => $"/api/v1/prescribers/{p.Id}", p => p.ETag)).RequirePermission(PrescriptionEndpoints.Create);

        prescribers.MapPatch("{prescriberId:guid}", async (Guid prescriberId, JsonObject body, HttpContext http, PrescriberService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(http.Actor(), prescriberId, body, etag, ct), p => p.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Manage);

        prescribers.MapPost("{prescriberId:guid}/deactivate", async (Guid prescriberId, HttpContext http, PrescriberService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.DeactivateAsync(http.Actor(), prescriberId, etag, ct), p => p.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Manage);

        return app;
    }
}
