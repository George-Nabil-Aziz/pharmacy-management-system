using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Prescriptions.Infrastructure.Attachments;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Endpoints;

/// <summary>Images and scans of a prescription (SPEC-08 §10). The files have no other address than the content endpoint here.</summary>
internal static class AttachmentEndpoints
{
    public static IEndpointRouteBuilder MapAttachmentEndpoints(this IEndpointRouteBuilder app)
    {
        var attachments = app.MapGroup("/api/v1/branches/{branchId}/prescriptions/{prescriptionId:guid}/attachments");

        attachments.MapGet("", async (Guid branchId, Guid prescriptionId, HttpContext http, AttachmentService service, CancellationToken ct)
            => http.Reply(await service.ListAsync(BranchAccess.Of(http, branchId), prescriptionId, ct))).RequirePermission(PrescriptionEndpoints.Read);

        attachments.MapPost("", async (Guid branchId, Guid prescriptionId, IFormFile? file, HttpContext http, AttachmentService service, CancellationToken ct) =>
        {
            if (file is null)
            {
                return http.Problem(Errors.Validation(("file", "COMMON.REQUIRED")));
            }

            await using var content = file.OpenReadStream();
            return http.ReplyCreated(await service.AddAsync(BranchAccess.Of(http, branchId), prescriptionId, content, ct),
                a => $"/api/v1/branches/{branchId}/prescriptions/{prescriptionId}/attachments/{a.AttachmentId}/content");
        }).RequirePermission(PrescriptionEndpoints.Create).DisableAntiforgery(); // requests are authorized with a bearer token, not with a cookie

        attachments.MapGet("{attachmentId:guid}/content", async (Guid branchId, Guid prescriptionId, Guid attachmentId, HttpContext http, AttachmentService service, CancellationToken ct) =>
        {
            var file = await service.OpenAsync(BranchAccess.Of(http, branchId), prescriptionId, attachmentId, ct);
            if (!file.IsSuccess)
            {
                return http.Problem(file.Error!);
            }

            http.Response.Headers.ContentDisposition = $"inline; filename=\"{file.Value!.FileName}\"";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Stream(file.Value.Content, file.Value.ContentType);
        }).RequirePermission(PrescriptionEndpoints.Read);

        attachments.MapDelete("{attachmentId:guid}", async (Guid branchId, Guid prescriptionId, Guid attachmentId, HttpContext http, AttachmentService service, CancellationToken ct)
            => http.Reply(await service.RemoveAsync(BranchAccess.Of(http, branchId), prescriptionId, attachmentId, ct))).RequirePermission(PrescriptionEndpoints.Create);

        return app;
    }
}
