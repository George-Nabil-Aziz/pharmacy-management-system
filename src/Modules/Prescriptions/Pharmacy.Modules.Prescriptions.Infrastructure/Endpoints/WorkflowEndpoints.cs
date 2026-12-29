using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Prescriptions.Infrastructure.Registration;
using Pharmacy.Modules.Prescriptions.Infrastructure.Workflow;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Endpoints;

public sealed record ResolveRequest(Guid? MedicineId);

public sealed record CancelRequest(string? Reason);

/// <summary>Lists, history and status changes of prescriptions (SPEC-08 §10).</summary>
internal static class WorkflowEndpoints
{
    private const string Verify = "prescriptions.prescriptions.verify";

    public static IEndpointRouteBuilder MapWorkflowEndpoints(this IEndpointRouteBuilder app)
    {
        // The URL of SPEC-07. It is mapped here because the Patients module does not know prescriptions.
        app.MapGet("/api/v1/patients/{patientId:guid}/prescriptions", async (Guid patientId, [AsParameters] PrescriptionQuery query, HttpContext http, PrescriptionSearch search, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!http.Actor().Can(PrescriptionEndpoints.Read))
            {
                return http.Problem(new Error("IDENTITY.PERMISSION_DENIED", "You do not have permission to do this.", ErrorKind.Forbidden));
            }

            var branch = BranchContext.Resolve(http);
            return branch.IsSuccess ? Reply(http, await search.OfPatientAsync(http.Actor(), branch.Value, http.EndpointName(), patientId, query, ct)) : http.Problem(branch.Error!);
        }).RequirePermission("patients.medical.read");

        var prescriptions = app.MapGroup("/api/v1/branches/{branchId}/prescriptions");

        prescriptions.MapGet("", async (Guid branchId, [AsParameters] PrescriptionQuery query, HttpContext http, PrescriptionSearch search, CancellationToken ct)
            => Reply(http, await search.OfBranchAsync(http.Actor(), branchId, http.EndpointName(), query, ct))).RequirePermission(PrescriptionEndpoints.Read);

        prescriptions.MapGet("{prescriptionId:guid}/history", async (Guid branchId, Guid prescriptionId, HttpContext http, PrescriptionReader reader, CancellationToken ct)
            => http.Reply(await reader.GetHistoryAsync(BranchAccess.Of(http, branchId), prescriptionId, ct))).RequirePermission(PrescriptionEndpoints.Read);

        prescriptions.MapPost("{prescriptionId:guid}/submit", async (Guid branchId, Guid prescriptionId, HttpContext http, PrescriptionWorkflow workflow, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await workflow.SubmitAsync(BranchAccess.Of(http, branchId), prescriptionId, etag, ct), p => p.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(PrescriptionEndpoints.Create);

        prescriptions.MapPost("{prescriptionId:guid}/verify", async (Guid branchId, Guid prescriptionId, VerificationInput body, HttpContext http, PrescriptionWorkflow workflow, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await workflow.VerifyAsync(BranchAccess.Of(http, branchId), prescriptionId, body, etag, ct), p => p.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Verify);

        // Apart from the prescription itself, so that only somebody who decides about it reads the allergies.
        prescriptions.MapGet("{prescriptionId:guid}/alerts", async (Guid branchId, Guid prescriptionId, HttpContext http, AllergyAlerts alerts, CancellationToken ct)
            => http.Reply(await alerts.GetAsync(BranchAccess.Of(http, branchId), prescriptionId, ct))).RequirePermission(Verify);

        prescriptions.MapPost("{prescriptionId:guid}/alert-overrides", async (Guid branchId, Guid prescriptionId, AlertOverrideInput body, HttpContext http, AllergyAlerts alerts, CancellationToken ct)
            => http.ReplyCreated(await alerts.AcknowledgeAsync(BranchAccess.Of(http, branchId), prescriptionId, body, ct), _ => $"/api/v1/branches/{branchId}/prescriptions/{prescriptionId}/alerts")).RequirePermission(Verify);

        prescriptions.MapPost("{prescriptionId:guid}/cancel", async (Guid branchId, Guid prescriptionId, CancelRequest body, HttpContext http, PrescriptionWorkflow workflow, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await workflow.CancelAsync(BranchAccess.Of(http, branchId), prescriptionId, body.Reason, etag, ct), p => p.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission("prescriptions.prescriptions.cancel");

        prescriptions.MapPost("{prescriptionId:guid}/refills", async (Guid branchId, Guid prescriptionId, HttpContext http, PrescriptionWorkflow workflow, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await workflow.StartRefillAsync(BranchAccess.Of(http, branchId), prescriptionId, etag, ct), p => p.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Verify);

        prescriptions.MapPost("{prescriptionId:guid}/items/{itemId:guid}/substitutions", async (Guid branchId, Guid prescriptionId, Guid itemId, SubstitutionInput body, HttpContext http, SubstitutionService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.ReplyCreated(await service.RecordAsync(BranchAccess.Of(http, branchId), prescriptionId, itemId, body, etag, ct), _ => $"/api/v1/branches/{branchId}/prescriptions/{prescriptionId}", u => u.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Verify);

        prescriptions.MapPost("{prescriptionId:guid}/items/{itemId:guid}/resolve", async (Guid branchId, Guid prescriptionId, Guid itemId, ResolveRequest body, HttpContext http, PrescriptionItemService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.ResolveAsync(BranchAccess.Of(http, branchId), prescriptionId, itemId, body.MedicineId, etag, ct), i => i.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Verify);

        return app;
    }

    private static IResult Reply(HttpContext http, Result<Page<PrescriptionListItem>> page) => page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
}
