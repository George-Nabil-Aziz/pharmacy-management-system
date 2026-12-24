using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Patients.Infrastructure.Medical;

namespace Pharmacy.Modules.Patients.Infrastructure.Endpoints;

public sealed record PatientAllergyStatusInput(string? AllergyStatus);

/// <summary>Allergies and the access log (SPEC-07 §10). Every endpoint that answers with medical data goes through <see cref="WithAccessAsync"/>.</summary>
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

        // Allergies are never deleted (FR-07-015); without this route the default-deny answer would be 403 instead of 405.
        patient.MapDelete("allergies/{allergyId:guid}", () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed)).RequirePermission(Manage);

        patient.MapPut("allergy-status", (Guid patientId, PatientAllergyStatusInput body, HttpContext http, AllergyService service, CancellationToken ct)
            => WithAccessAsync(http, async access => http.Reply(await service.SetPatientStatusAsync(access, patientId, body.AllergyStatus, ct)))).RequirePermission(Manage);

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
        var route = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        return await handle(new MedicalAccess(http.Actor(), branch.Value, $"{http.Request.Method} {route}"));
    }
}
