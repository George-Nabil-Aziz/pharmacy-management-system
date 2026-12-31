using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.Modules.Finance.Infrastructure.Expenses;

public sealed record ExpenseReasonRequest(string? Reason);

/// <summary>Expenses and their categories (SPEC-09 §10). The expenses report is one of the reports.</summary>
public static class ExpenseEndpoints
{
    private const string Manage = "finance.expenses.manage";
    private const string Approve = "finance.expenses.approve";

    public static IEndpointRouteBuilder MapExpenseEndpoints(this IEndpointRouteBuilder app)
    {
        var categories = app.MapGroup("/api/v1/expense-categories");
        categories.MapGet("", async (bool? isActive, HttpContext http, ExpenseCategories service, CancellationToken ct) => Results.Ok(new { items = await service.ListAsync(http.Actor(), isActive, ct) })).RequirePermission(Manage);
        categories.MapPost("", async (ExpenseCategoryInput body, HttpContext http, ExpenseCategories service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), body, ct), c => $"/api/v1/expense-categories/{c.Id}", c => c.ETag)).RequirePermission(Manage);
        categories.MapPut("{categoryId:guid}", async (Guid categoryId, ExpenseCategoryInput body, HttpContext http, ExpenseCategories service, CancellationToken ct)
            => http.IfMatch() is { } etag ? http.Reply(await service.RenameAsync(http.Actor(), categoryId, body, etag, ct), c => c.ETag) : http.Problem(Errors.PreconditionRequired)).RequirePermission(Manage);
        foreach (var (action, active) in new[] { ("activate", true), ("deactivate", false) })
        {
            categories.MapPost($"{{categoryId:guid}}/{action}", async (Guid categoryId, HttpContext http, ExpenseCategories service, CancellationToken ct)
                => http.Reply(await service.SetActiveAsync(http.Actor(), categoryId, active, ct), c => c.ETag)).RequirePermission(Manage);
        }

        var expenses = app.MapGroup("/api/v1/branches/{branchId}/expenses");
        expenses.MapGet("", async (Guid branchId, [AsParameters] ExpenseFilter filter, HttpContext http, ExpenseService service, CancellationToken ct) =>
        {
            var page = await service.ListAsync(http.Actor(), branchId, filter, ct);
            return page.IsSuccess ? page.Value!.ToResult() : http.Problem(page.Error!);
        }).RequireEitherPermission(Manage, Approve);
        expenses.MapGet("{expenseId:guid}", async (Guid branchId, Guid expenseId, HttpContext http, ExpenseService service, CancellationToken ct)
            => http.Reply(await service.GetAsync(http.Actor(), branchId, expenseId, ct))).RequireEitherPermission(Manage, Approve);
        expenses.MapPost("", async (Guid branchId, ExpenseInput body, HttpContext http, ExpenseService service, CancellationToken ct)
            => http.ReplyCreated(await service.RecordAsync(http.Actor(), branchId, body, http.IdempotentRequest(), ct), e => $"/api/v1/branches/{branchId}/expenses/{e.Id}")).RequirePermission(Manage).RequireIdempotencyKey();
        expenses.MapPost("{expenseId:guid}/reverse", async (Guid branchId, Guid expenseId, ExpenseReasonRequest body, HttpContext http, ExpenseService service, CancellationToken ct)
            => http.Reply(await service.ReverseAsync(http.Actor(), branchId, expenseId, body.Reason, http.IdempotentRequest(), ct))).RequirePermission(Manage).RequireIdempotencyKey();
        expenses.MapPost("{expenseId:guid}/approve", async (Guid branchId, Guid expenseId, HttpContext http, ExpenseService service, CancellationToken ct)
            => http.Reply(await service.ApproveAsync(http.Actor(), branchId, expenseId, http.IdempotentRequest(), ct))).RequirePermission(Approve).RequireIdempotencyKey();
        expenses.MapPost("{expenseId:guid}/reject", async (Guid branchId, Guid expenseId, ExpenseReasonRequest body, HttpContext http, ExpenseService service, CancellationToken ct)
            => http.Reply(await service.RejectAsync(http.Actor(), branchId, expenseId, body.Reason, http.IdempotentRequest(), ct))).RequirePermission(Approve).RequireIdempotencyKey();

        expenses.MapPost("{expenseId:guid}/attachments", async (Guid branchId, Guid expenseId, IFormFile? file, HttpContext http, ExpenseAttachments service, CancellationToken ct) =>
        {
            if (file is null)
            {
                return http.Problem(Errors.Validation(("file", "COMMON.REQUIRED")));
            }

            await using var content = file.OpenReadStream();
            return http.ReplyCreated(await service.AddAsync(http.Actor(), branchId, expenseId, content, ct), _ => $"/api/v1/branches/{branchId}/expenses/{expenseId}");
        }).RequirePermission(Manage).DisableAntiforgery(); // requests are authorized with a bearer token, not with a cookie
        expenses.MapGet("{expenseId:guid}/attachments/{expenseAttachmentId:guid}", async (Guid branchId, Guid expenseId, Guid expenseAttachmentId, HttpContext http, ExpenseAttachments service, CancellationToken ct) =>
        {
            var file = await service.OpenAsync(http.Actor(), branchId, expenseId, expenseAttachmentId, ct);
            if (!file.IsSuccess)
            {
                return http.Problem(file.Error!);
            }

            http.Response.Headers.ContentDisposition = "inline";
            return Results.Stream(file.Value.Content, file.Value.ContentType);
        }).RequireEitherPermission(Manage, Approve);
        return app;
    }
}
