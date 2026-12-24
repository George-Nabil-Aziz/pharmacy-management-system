using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Prescriptions.Infrastructure.Dispensing;

namespace Pharmacy.Modules.Prescriptions.Infrastructure.Endpoints;

/// <summary>The register of controlled medicines (US-08-15). It has no endpoint that changes an entry.</summary>
internal static class RegisterEndpoints
{
    private const string Read = "prescriptions.controlled-register.read";

    public static IEndpointRouteBuilder MapRegisterEndpoints(this IEndpointRouteBuilder app)
    {
        var register = app.MapGroup("/api/v1/branches/{branchId}/controlled-register");

        register.MapGet("", async (Guid branchId, [AsParameters] RegisterFilter filter, HttpContext http, ControlledRegister entries, CancellationToken ct) =>
        {
            var page = await entries.ListAsync(BranchAccess.Of(http, branchId), filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission(Read);

        register.MapPost("exports", async (Guid branchId, RegisterExportInput body, HttpContext http, ControlledRegister entries, CancellationToken ct) =>
        {
            var export = await entries.ExportAsync(BranchAccess.Of(http, branchId), body, ct);
            return !export.IsSuccess ? http.Problem(export.Error!)
                : export.Value!.File is { } file ? Results.File(file, "text/csv; charset=utf-8", "controlled-register.csv")
                : Results.Ok(new { items = export.Value.Entries });
        }).RequirePermission(Read);

        return app;
    }
}
