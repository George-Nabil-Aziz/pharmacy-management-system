using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Procurement.Infrastructure.Payables;
using Pharmacy.Modules.Procurement.Infrastructure.Payments;

namespace Pharmacy.Modules.Procurement.Infrastructure.Endpoints;

public sealed record AllocationsRequest(IReadOnlyList<AllocationInput?>? Allocations);

/// <summary>Payments to suppliers and their accounts (SPEC-05 §10.1). The aging report is an endpoint of Finance.</summary>
public static class PaymentEndpoints
{
    private const string Read = "procurement.supplier-ledger.read";
    private const string Create = "procurement.supplier-payments.create";

    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        var payments = app.MapGroup("/api/v1/branches/{branchId}/supplier-payments");

        payments.MapGet("", async (Guid branchId, [AsParameters] PaymentFilter filter, HttpContext http, PaymentQueries queries, CancellationToken ct) =>
        {
            var page = await queries.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequirePermission(Read);

        payments.MapGet("{paymentId:guid}", async (Guid branchId, Guid paymentId, HttpContext http, PaymentQueries queries, CancellationToken ct)
            => http.Reply(await queries.GetAsync(http.Actor(), branchId, paymentId, ct))).RequirePermission(Read);

        payments.MapPost("", async (Guid branchId, PaymentInput body, HttpContext http, PaymentService service, CancellationToken ct)
            => http.ReplyCreated(await service.RecordAsync(http.Actor(), branchId, body, http.IdempotentRequest(), ct), p => $"/api/v1/branches/{branchId}/supplier-payments/{p.Id}"))
            .RequirePermission(Create).RequireIdempotencyKey();

        payments.MapPost("{paymentId:guid}/allocations", async (Guid branchId, Guid paymentId, AllocationsRequest body, HttpContext http, PaymentService service, CancellationToken ct)
            => http.Reply(await service.AllocateAsync(http.Actor(), branchId, paymentId, body.Allocations, http.IdempotentRequest(), ct))).RequirePermission(Create).RequireIdempotencyKey();

        payments.MapPost("{paymentId:guid}/reverse", async (Guid branchId, Guid paymentId, ReasonRequest body, HttpContext http, PaymentService service, CancellationToken ct)
            => http.Reply(await service.ReverseAsync(http.Actor(), branchId, paymentId, body.Reason, http.IdempotentRequest(), ct))).RequirePermission("procurement.supplier-payments.reverse").RequireIdempotencyKey();

        app.MapGet("/api/v1/branches/{branchId}/suppliers/{supplierId:guid}/open-invoices", async (Guid branchId, Guid supplierId, decimal? amount, HttpContext http, PaymentQueries queries, CancellationToken ct)
            => http.Reply(await queries.OpenInvoicesAsync(http.Actor(), branchId, supplierId, amount, ct))).RequirePermission(Create);

        app.MapPost("/api/v1/branches/{branchId}/suppliers/{supplierId:guid}/opening-balance", async (Guid branchId, Guid supplierId, OpeningBalanceInput body, HttpContext http, OpeningBalanceService service, CancellationToken ct)
            => http.ReplyCreated(await service.RecordAsync(http.Actor(), branchId, supplierId, body, http.IdempotentRequest(), ct), _ => $"/api/v1/suppliers/{supplierId}/ledger?branchId={branchId}"))
            .RequirePermission("procurement.supplier-ledger.manage").RequireIdempotencyKey();

        app.MapGet("/api/v1/suppliers/{supplierId:guid}/ledger", async (Guid supplierId, [AsParameters] StatementFilter filter, string? format, string? lang, HttpContext http, SupplierStatement statement, CancellationToken ct) =>
        {
            if (format != "csv")
            {
                return format is null or "json" ? http.Reply(await statement.GetAsync(http.Actor(), supplierId, filter, ct)) : http.Problem(Errors.Validation(("format", "REPORTS.UNSUPPORTED_FORMAT")));
            }

            var file = await statement.ExportAsync(http.Actor(), supplierId, filter, arabic: lang == "ar", ct);
            return file.IsSuccess ? Results.File(file.Value!, "text/csv; charset=utf-8", "supplier-statement.csv") : http.Problem(file.Error!);
        }).RequirePermission(Read);

        return app;
    }
}
