using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Endpoints;

/// <summary>The history of a patient, at the URLs of SPEC-07 §10. Nothing here can be changed (BR-07-012).</summary>
public static class PatientHistoryEndpoints
{
    private const string Medications = "/api/v1/patients/{patientId:guid}/medication-history";
    private const string Purchases = "/api/v1/patients/{patientId:guid}/purchase-history";
    private const string ReadMedical = "patients.medical.read";
    private const string ReadProfiles = "patients.profiles.read";
    private static readonly Error SalesDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to see sales.", ErrorKind.Forbidden);

    public static IEndpointRouteBuilder MapPatientHistoryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(Medications, async (Guid patientId, [AsParameters] PatientHistoryQuery query, HttpContext http, PatientHistory history, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var branch = BranchContext.Resolve(http);
            return branch.IsSuccess ? Reply(http, await history.MedicationsAsync(http.Actor(), branch.Value, http.EndpointName(), patientId, query, ct)) : http.Problem(branch.Error!);
        }).RequirePermission(ReadMedical);
        app.MapNotAllowed(Medications, ReadMedical, "POST", "PUT", "PATCH", "DELETE");

        app.MapGet(Purchases, async (Guid patientId, [AsParameters] PatientHistoryQuery query, HttpContext http, PatientHistory history, CancellationToken ct)
            => http.Actor().Can("sales.sales.read") ? Reply(http, await history.PurchasesAsync(http.Actor(), patientId, query, ct)) : http.Problem(SalesDenied)).RequirePermission(ReadProfiles);
        app.MapNotAllowed(Purchases, ReadProfiles, "POST", "PUT", "PATCH", "DELETE");
        return app;
    }

    private static IResult Reply<T>(HttpContext http, Result<Page<T>> page) => page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
}
