using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Patients.Infrastructure.Consents;
using Pharmacy.Modules.Patients.Infrastructure.Profiles;

namespace Pharmacy.Modules.Patients.Infrastructure.Endpoints;

public sealed record ReasonRequest(string? Reason);

/// <summary>Patient profiles, search and consents (SPEC-07 §10). None of these answers contains medical data.</summary>
public static class PatientEndpoints
{
    private const string Read = "patients.profiles.read";
    private const string Manage = "patients.profiles.manage";

    public static IEndpointRouteBuilder MapPatientEndpoints(this IEndpointRouteBuilder app)
    {
        var patients = app.MapGroup("/api/v1/patients");

        patients.MapGet("", async (string? q, string? phone, string? code, bool? includeInactive, int? page, int? pageSize, HttpContext http, PatientSearch search, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            if (!paging.IsSuccess)
            {
                return http.Problem(paging.Error!);
            }

            var result = await search.FindAsync(http.Actor(), new PatientSearchQuery(q, phone, code, includeInactive ?? false), paging.Value!, ct);
            if (result.Error?.Kind == ErrorKind.TooManyRequests)
            {
                http.Response.Headers.RetryAfter = "60";
            }

            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission(Read);

        patients.MapPost("", async (PatientInput body, HttpContext http, PatientService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), body, ct), p => $"/api/v1/patients/{p.Id}", p => p.ETag)).RequirePermission(Manage);

        patients.MapGet("duplicate-candidates", async (int? page, int? pageSize, HttpContext http, PatientDuplicates duplicates, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            return paging.IsSuccess ? (await duplicates.ListAsync(http.Actor(), paging.Value!, ct)).ToResult() : http.Problem(paging.Error!);
        }).RequirePermission("patients.profiles.merge");

        patients.MapGet("{patientId:guid}", async (Guid patientId, HttpContext http, PatientService service, CancellationToken ct)
            => http.Reply(await service.GetAsync(http.Actor(), patientId, ct), p => p.ETag)).RequirePermission(Read);

        patients.MapPut("{patientId:guid}", async (Guid patientId, PatientInput body, HttpContext http, PatientService service, CancellationToken ct)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(http.Actor(), patientId, body, etag, ct), p => p.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission(Manage);

        patients.MapPost("{patientId:guid}/deactivate", async (Guid patientId, ReasonRequest body, HttpContext http, PatientService service, CancellationToken ct)
            => http.Reply(await service.DeactivateAsync(http.Actor(), patientId, body.Reason, ct), p => p.ETag)).RequirePermission(Manage);

        patients.MapPost("{patientId:guid}/reactivate", async (Guid patientId, HttpContext http, PatientService service, CancellationToken ct)
            => http.Reply(await service.ReactivateAsync(http.Actor(), patientId, ct), p => p.ETag)).RequirePermission(Manage);

        patients.MapNotAllowed("{patientId:guid}", Manage, "DELETE"); // BR-07-005

        patients.MapPost("{patientId:guid}/anonymize", async (Guid patientId, AnonymizeInput body, HttpContext http, PatientAnonymization anonymization, CancellationToken ct)
            => http.Reply(await anonymization.AnonymizeAsync(http.Actor(), patientId, body, http.IdempotentRequest(), ct))).RequirePermission("patients.data.anonymize").RequireIdempotencyKey();

        patients.MapPost("{patientId:guid}/merge", async (Guid patientId, MergeInput body, HttpContext http, PatientMerge merge, CancellationToken ct) =>
        {
            var branch = BranchContext.Resolve(http);
            return branch.IsSuccess ? http.Reply(await merge.MergeAsync(http.Actor(), branch.Value, patientId, body, http.IdempotentRequest(), ct)) : http.Problem(branch.Error!);
        }).RequirePermission("patients.profiles.merge").RequireIdempotencyKey();

        patients.MapGet("{patientId:guid}/consents", async (Guid patientId, HttpContext http, ConsentService service, CancellationToken ct)
            => http.Reply(await service.ListAsync(http.Actor(), patientId, ct))).RequirePermission(Read);

        patients.MapPost("{patientId:guid}/consents", async (Guid patientId, ConsentInput body, HttpContext http, ConsentService service, CancellationToken ct) =>
        {
            var branch = BranchContext.Resolve(http);
            return branch.IsSuccess
                ? http.ReplyCreated(await service.RecordAsync(http.Actor(), branch.Value, patientId, body, ct), _ => $"/api/v1/patients/{patientId}/consents")
                : http.Problem(branch.Error!);
        }).RequirePermission(Manage);

        return app;
    }
}
