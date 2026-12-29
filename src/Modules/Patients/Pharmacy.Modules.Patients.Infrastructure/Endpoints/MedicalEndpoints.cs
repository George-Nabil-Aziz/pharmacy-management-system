using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Patients.Infrastructure.Medical;
using Pharmacy.Modules.Patients.Infrastructure.Profiles;

namespace Pharmacy.Modules.Patients.Infrastructure.Endpoints;

public sealed record PatientAllergyStatusInput(string? AllergyStatus);

/// <summary>Allergies, chronic conditions, notes, the national ID and the access log (SPEC-07 §10). Every endpoint that answers with medical data goes through <see cref="WithAccessAsync"/>.</summary>
public static class MedicalEndpoints
{
    private const string Read = "patients.medical.read";
    private const string Manage = "patients.medical.manage";

    public static IEndpointRouteBuilder MapMedicalEndpoints(this IEndpointRouteBuilder app)
    {
        var patient = app.MapGroup("/api/v1/patients/{patientId:guid}");

        patient.MapGet("allergies", (Guid patientId, bool? includeInactive, HttpContext http, AllergyService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.Reply(await service.ListAsync(access, patientId, includeInactive ?? false, ct)))).RequirePermission(Read);

        patient.MapPost("allergies", (Guid patientId, AllergyInput body, HttpContext http, AllergyService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.ReplyCreated(await service.AddAsync(access, patientId, body, ct), _ => $"/api/v1/patients/{patientId}/allergies", a => a.ETag))).RequirePermission(Manage);

        patient.MapPut("allergies/{allergyId:guid}", (Guid patientId, Guid allergyId, AllergyDetails body, HttpContext http, AllergyService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(access, patientId, allergyId, body, etag, ct), a => a.ETag)
                : http.Problem(Errors.PreconditionRequired))).RequirePermission(Manage);

        patient.MapPost("allergies/{allergyId:guid}/status", (Guid patientId, Guid allergyId, AllergyStatusInput body, HttpContext http, AllergyService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.Reply(await service.SetStatusAsync(access, patientId, allergyId, body, ct), a => a.ETag))).RequirePermission(Manage);

        patient.MapNotAllowed("allergies/{allergyId:guid}", Manage, "DELETE"); // FR-07-015

        patient.MapPut("allergy-status", (Guid patientId, PatientAllergyStatusInput body, HttpContext http, AllergyService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.Reply(await service.SetPatientStatusAsync(access, patientId, body.AllergyStatus, ct)))).RequirePermission(Manage);

        patient.MapGet("conditions", (Guid patientId, HttpContext http, ConditionService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.Reply(await service.ListAsync(access, patientId, ct)))).RequirePermission(Read);

        patient.MapPost("conditions", (Guid patientId, ConditionInput body, HttpContext http, ConditionService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.ReplyCreated(await service.AddAsync(access, patientId, body, ct), _ => $"/api/v1/patients/{patientId}/conditions", c => c.ETag))).RequirePermission(Manage);

        patient.MapPut("conditions/{conditionId:guid}", (Guid patientId, Guid conditionId, ConditionInput body, HttpContext http, ConditionService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(access, patientId, conditionId, body, etag, ct), c => c.ETag)
                : http.Problem(Errors.PreconditionRequired))).RequirePermission(Manage);

        patient.MapPost("conditions/{conditionId:guid}/status", (Guid patientId, Guid conditionId, ConditionStatusInput body, HttpContext http, ConditionService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.Reply(await service.SetStatusAsync(access, patientId, conditionId, body, ct), c => c.ETag))).RequirePermission(Manage);

        patient.MapNotAllowed("conditions/{conditionId:guid}", Manage, "DELETE");

        patient.MapGet("notes", (Guid patientId, HttpContext http, NoteService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.Reply(await service.ListAsync(access, patientId, ct)))).RequirePermission(Read);

        patient.MapPost("notes", (Guid patientId, NoteInput body, HttpContext http, NoteService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.ReplyCreated(await service.AddAsync(access, patientId, body, ct), _ => $"/api/v1/patients/{patientId}/notes"))).RequirePermission(Manage);

        patient.MapNotAllowed("notes/{noteId:guid}", Read, "PUT", "PATCH", "DELETE"); // a note is amended by another note

        patient.MapPost("national-id/reveal", (Guid patientId, HttpContext http, PatientService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.Reply(await service.RevealNationalIdAsync(access, patientId, ct)))).RequirePermission("patients.profiles.manage");

        // 202: a job makes the file. State and download are the same for all kinds of files (/api/v1/exports).
        patient.MapPost("exports", (Guid patientId, HttpContext http, PatientDataRequests requests, CancellationToken ct)
            => WithAccessAsync(http, async access =>
            {
                var requested = await requests.RequestAsync(access, patientId, http.IdempotentRequest(), ct);
                return requested.IsSuccess ? Results.Accepted($"/api/v1/exports/{requested.Value!.Id}", requested.Value) : http.Problem(requested.Error!);
            })).RequirePermission("patients.data.export").RequireIdempotencyKey();

        // Its other types need no medical permission, so they are left out and not refused (US-07-12-AC2).
        patient.MapGet("timeline", (Guid patientId, string? types, string? cursor, int? limit, HttpContext http, PatientTimeline timeline, CancellationToken ct)
            => WithAccessAsync(http, async access =>
            {
                var page = await timeline.ListAsync(access, patientId, new TimelineQuery(types, cursor, limit), ct);
                return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
            })).RequirePermission("patients.profiles.read");

        patient.MapGet("access-logs", async (Guid patientId, string? category, Guid? userId, DateTimeOffset? from, DateTimeOffset? to, string? cursor, int? limit, HttpContext http, MedicalAccessLog log, CancellationToken ct)
            => http.Reply(await log.ListAsync(http.Actor(), patientId, new AccessLogQuery(category, userId, from, to, cursor, limit), ct))).RequirePermission("patients.access-logs.read");

        return app;
    }

    private static async Task<IResult> WithAccessAsync(HttpContext http, Func<MedicalAccess, Task<IResult>> handle)
    {
        var branch = BranchContext.Resolve(http);
        if (!branch.IsSuccess)
        {
            return http.Problem(branch.Error!);
        }

        http.Response.Headers.CacheControl = "no-store";
        return await handle(new MedicalAccess(http.Actor(), branch.Value, http.EndpointName()));
    }
}
