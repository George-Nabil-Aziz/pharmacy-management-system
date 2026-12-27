using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Inventory.Infrastructure.Documents;

namespace Pharmacy.Modules.Inventory.Infrastructure.Endpoints;

public sealed record RejectionRequest(string? Reason);

/// <summary>Adjustments and write-offs of a branch with their approval (US-04-11, US-04-12, US-04-13).</summary>
public static class CorrectionEndpoints
{
    private const string Adjustments = BatchEndpoints.BranchPath + "/adjustments";
    private const string WriteOffs = BatchEndpoints.BranchPath + "/write-offs";
    private const string CreateAdjustment = "inventory.adjustments.create";
    private const string CreateWriteOff = "inventory.write-offs.create";

    public static IEndpointRouteBuilder MapCorrectionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapDocumentReads(Adjustments, DocumentType.Adjustment, "inventory.movements.read");
        app.MapWorkflow(Adjustments, DocumentType.Adjustment, CreateAdjustment, "inventory.adjustments.approve");
        app.MapPost(Adjustments, async (Guid branchId, AdjustmentInput input, HttpContext http, CorrectionDrafts drafts, CancellationToken ct)
            => http.ReplyCreated(await drafts.SaveAdjustmentAsync(http.Actor(), branchId, null, input, null, ct), d => $"{http.Request.Path}/{d.Id}", d => d.Etag)).RequirePermission(CreateAdjustment);
        app.MapPut(Adjustments + "/{id:guid}", async (Guid branchId, Guid id, AdjustmentInput input, HttpContext http, CorrectionDrafts drafts, CancellationToken ct)
            => http.Reply(await drafts.SaveAdjustmentAsync(http.Actor(), branchId, id, input, http.IfMatch(), ct), d => d.Etag)).RequirePermission(CreateAdjustment);

        app.MapDocumentReads(WriteOffs, DocumentType.WriteOff, CreateWriteOff);
        app.MapWorkflow(WriteOffs, DocumentType.WriteOff, CreateWriteOff, "inventory.write-offs.approve");
        app.MapPost(WriteOffs, async (Guid branchId, WriteOffInput input, HttpContext http, CorrectionDrafts drafts, CancellationToken ct)
            => http.ReplyCreated(await drafts.SaveWriteOffAsync(http.Actor(), branchId, null, input, null, ct), d => $"{http.Request.Path}/{d.Id}", d => d.Etag)).RequirePermission(CreateWriteOff);
        app.MapPut(WriteOffs + "/{id:guid}", async (Guid branchId, Guid id, WriteOffInput input, HttpContext http, CorrectionDrafts drafts, CancellationToken ct)
            => http.Reply(await drafts.SaveWriteOffAsync(http.Actor(), branchId, id, input, http.IfMatch(), ct), d => d.Etag)).RequirePermission(CreateWriteOff);
        app.MapPost(WriteOffs + "/expired-prefill", async (Guid branchId, HttpContext http, CorrectionDrafts drafts, CancellationToken ct)
            => http.ReplyCreated(await drafts.PrefillExpiredAsync(http.Actor(), branchId, ct), d => $"/api/v1/branches/{branchId}/inventory/write-offs/{d.Id}", d => d.Etag)).RequirePermission(CreateWriteOff);
        return app;
    }

    private static void MapWorkflow(this IEndpointRouteBuilder app, string path, string type, string create, string approve)
    {
        app.MapDiscard(path, type, create);

        app.MapPost(path + "/{id:guid}/submit", async (Guid branchId, Guid id, HttpContext http, DocumentWorkflow workflow, CancellationToken ct)
            => http.Reply(await workflow.SubmitAsync(http.Actor(), branchId, type, id, http.IfMatch(), http.IdempotentRequest(), ct), d => d.Etag)).RequirePermission(create).RequireIdempotencyKey();

        app.MapPost(path + "/{id:guid}/approve", async (Guid branchId, Guid id, HttpContext http, DocumentWorkflow workflow, CancellationToken ct)
            => http.Reply(await workflow.ApproveAsync(http.Actor(), branchId, type, id, http.IdempotentRequest(), ct), d => d.Etag)).RequirePermission(approve).RequireIdempotencyKey();

        app.MapPost(path + "/{id:guid}/reject", async (Guid branchId, Guid id, RejectionRequest body, HttpContext http, DocumentWorkflow workflow, CancellationToken ct)
            => http.Reply(await workflow.RejectAsync(http.Actor(), branchId, type, id, body.Reason, http.IfMatch(), ct), d => d.Etag)).RequirePermission(approve);
    }
}
