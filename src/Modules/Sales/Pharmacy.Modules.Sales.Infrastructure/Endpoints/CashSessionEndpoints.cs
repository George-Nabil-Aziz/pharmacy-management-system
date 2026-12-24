using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;

namespace Pharmacy.Modules.Sales.Infrastructure.Endpoints;

/// <summary>Cash sessions (SPEC-06 §10). The services check who owns a session.</summary>
public static class CashSessionEndpoints
{
    private const string OpenClose = "sales.cash-sessions.open-close";
    private static readonly Error ReportDenied = new("IDENTITY.PERMISSION_DENIED", "You do not have permission to see the report of this cash session.", ErrorKind.Forbidden);
    private static readonly Error ReportNotFound = new("REPORTS.CASH_SESSION_NOT_FOUND", "The cash session was not found.", ErrorKind.NotFound);

    public static IEndpointRouteBuilder MapCashSessionEndpoints(this IEndpointRouteBuilder app)
    {
        var sessions = app.MapGroup("/api/v1/branches/{branchId}/cash-sessions");

        sessions.MapPost("", async (Guid branchId, OpenCashSessionInput body, HttpContext http, CashSessionService service, CancellationToken ct)
            => http.ReplyCreated(await service.OpenAsync(http.Actor(), branchId, body, http.IdempotentRequest(), ct), s => Url(branchId, s.Id))).RequirePermission(OpenClose).RequireIdempotencyKey();

        sessions.MapGet("", async (Guid branchId, string? status, Guid? userId, DateOnly? from, DateOnly? to, int? page, int? pageSize, HttpContext http, CashSessionService service, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            if (!paging.IsSuccess)
            {
                return http.Problem(paging.Error!);
            }

            var result = await service.ListAsync(http.Actor(), branchId, new CashSessionQuery(status, userId, from, to), paging.Value!, ct);
            return result.IsSuccess ? result.Value!.ToResult() : http.Problem(result.Error!);
        }).RequirePermission(CashSessionService.Manage);

        sessions.MapGet("current", async (Guid branchId, HttpContext http, CashSessionService service, CancellationToken ct)
            => http.Reply(await service.CurrentAsync(http.Actor(), branchId, ct))).RequirePermission(OpenClose);

        sessions.MapGet("{sessionId:guid}", async (Guid branchId, Guid sessionId, HttpContext http, CashSessionService service, CancellationToken ct)
            => http.Reply(await service.GetAsync(http.Actor(), branchId, sessionId, ct))).RequirePermission(OpenClose);

        sessions.MapGet("{sessionId:guid}/report", async (Guid branchId, Guid sessionId, HttpContext http, CashSessionReports reports, CancellationToken ct)
            => http.Reply(await reports.GetAsync(http.Actor(), branchId, sessionId, ct))).RequirePermission(OpenClose);

        // The same report among the reports of SPEC-09, where an accountant reaches it too (US-09-07). Several permissions open it, so it checks them itself.
        app.MapGet("/api/v1/branches/{branchId}/reports/cash-sessions/{sessionId:guid}", async (Guid branchId, Guid sessionId, HttpContext http, CashSessionReports reports, CancellationToken ct) =>
        {
            var actor = http.Actor();
            if (!actor.Can(OpenClose) && !actor.Can(CashSessionService.Manage) && !actor.Can(CashSessionService.FinanceReports))
            {
                return http.Problem(ReportDenied);
            }

            var report = await reports.GetAsync(actor, branchId, sessionId, ct);
            return report.Error == CashLedger.NotFound ? http.Problem(ReportNotFound) : report.Error == CashLedger.NotOwned ? http.Problem(ReportDenied) : http.Reply(report);
        }).RequireSignedIn();

        sessions.MapPost("{sessionId:guid}/movements", async (Guid branchId, Guid sessionId, CashInOutInput body, HttpContext http, CashInOut service, CancellationToken ct)
            => http.ReplyCreated(await service.RecordAsync(http.Actor(), branchId, sessionId, body, http.IdempotentRequest(), ct), _ => Url(branchId, sessionId)))
            .RequirePermission("finance.cash.manage").RequireIdempotencyKey();

        sessions.MapPost("{sessionId:guid}/close", async (Guid branchId, Guid sessionId, CloseCashSessionInput body, HttpContext http, CashSessionCloser closer, CancellationToken ct)
            => http.Reply(await closer.CloseAsync(http.Actor(), branchId, sessionId, body, forced: false, http.IdempotentRequest(), ct))).RequirePermission(OpenClose).RequireIdempotencyKey();

        sessions.MapPost("{sessionId:guid}/force-close", async (Guid branchId, Guid sessionId, CloseCashSessionInput body, HttpContext http, CashSessionCloser closer, CancellationToken ct)
            => http.Reply(await closer.CloseAsync(http.Actor(), branchId, sessionId, body, forced: true, http.IdempotentRequest(), ct))).RequirePermission(CashSessionService.Manage).RequireIdempotencyKey();

        return app;
    }

    private static string Url(Guid branchId, Guid sessionId) => $"/api/v1/branches/{branchId}/cash-sessions/{sessionId}";
}
