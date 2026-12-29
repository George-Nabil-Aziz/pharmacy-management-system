using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Procurement.Infrastructure.Reporting;

namespace Pharmacy.Modules.Procurement.Infrastructure.Endpoints;

/// <summary>Performance of suppliers and comparison of their prices (US-05-23, US-05-24).</summary>
public static class SupplierAnalysisEndpoints
{
    private const string Read = "procurement.purchase-orders.read";

    public static IEndpointRouteBuilder MapSupplierAnalysisEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/branches/{branchId}/supplier-performance", async (Guid branchId, DateOnly? from, DateOnly? to, HttpContext http, SupplierPerformanceReport report, CancellationToken ct)
            => http.Reply(await report.ListAsync(http.Actor(), new AnalysisFilter(branchId, from, to), ct))).RequirePermission(Read);

        app.MapGet("/api/v1/suppliers/{supplierId:guid}/performance", async (Guid supplierId, [AsParameters] AnalysisFilter filter, HttpContext http, SupplierPerformanceReport report, CancellationToken ct)
            => http.Reply(await report.GetAsync(http.Actor(), supplierId, filter, ct))).RequirePermission(Read);

        // The answer is about costs, so the service also asks for catalog.costs.read.
        app.MapGet("/api/v1/medicines/{medicineId:guid}/supplier-prices", async (Guid medicineId, [AsParameters] AnalysisFilter filter, HttpContext http, SupplierPriceComparison comparison, CancellationToken ct)
            => http.Reply(await comparison.CompareAsync(http.Actor(), medicineId, filter, ct))).RequirePermission(Read);

        return app;
    }
}
