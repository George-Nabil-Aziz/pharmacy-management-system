using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;
using Pharmacy.Modules.Sales.Infrastructure.Selling;

namespace Pharmacy.Modules.Sales.Infrastructure.Endpoints;

/// <summary>What the POS reads before a sale (SPEC-06 §10).</summary>
public static class PosEndpoints
{
    private const string Sell = "sales.pos.sell";

    public static IEndpointRouteBuilder MapPosEndpoints(this IEndpointRouteBuilder app)
    {
        var pos = app.MapGroup("/api/v1/branches/{branchId}/pos");

        pos.MapGet("medicines/search", async (Guid branchId, string? q, int? limit, HttpContext http, PosMedicines medicines, CancellationToken ct) =>
        {
            var found = await medicines.SearchAsync(http.Actor(), branchId, q, limit, ct);
            return found.IsSuccess ? Results.Ok(new { items = found.Value }) : http.Problem(found.Error!);
        }).RequirePermission(Sell);

        pos.MapGet("medicines/by-barcode/{code}", async (Guid branchId, string code, HttpContext http, PosMedicines medicines, CancellationToken ct)
            => http.Reply(await medicines.FindByBarcodeAsync(http.Actor(), branchId, code, ct))).RequirePermission(Sell);

        pos.MapGet("medicines/{medicineId:guid}/alternatives", async (Guid branchId, Guid medicineId, HttpContext http, PosMedicines medicines, CancellationToken ct)
            => http.Reply(await medicines.AlternativesAsync(http.Actor(), branchId, medicineId, ct))).RequirePermission(Sell);

        pos.MapPost("quote", async (Guid branchId, QuoteInput body, HttpContext http, QuoteService quotes, CancellationToken ct)
            => http.Reply(await quotes.QuoteAsync(http.Actor(), branchId, body, ct))).RequirePermission(Sell);

        // The URL of SPEC-07. It is mapped here because only this module knows which approval a sale needs.
        app.MapPost("/api/v1/branches/{branchId}/patients/{patientId:guid}/allergy-checks", async (Guid branchId, Guid patientId, AllergyCheckInput body, HttpContext http, LinkedPatients patients, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var actor = http.Actor();
            var access = new SaleAccess(actor.OrganizationId, branchId, actor.UserId, actor.FullName, http.EndpointName(), actor.CorrelationId);
            return http.Reply(await patients.CheckAsync(access, actor, patientId, body, ct));
        }).RequirePermission(Sell);

        // The URL of SPEC-08, here for the same reason: the cart needs prices and stock, which Prescriptions does not know.
        app.MapGet("/api/v1/branches/{branchId}/prescriptions/{prescriptionId:guid}/dispensing-context", async (Guid branchId, Guid prescriptionId, HttpContext http, PrescriptionCarts carts, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return http.Reply(await carts.GetAsync(http.Actor(), branchId, prescriptionId, http.EndpointName(), ct));
        }).RequirePermission(PrescriptionRules.Dispense);

        return app;
    }
}
