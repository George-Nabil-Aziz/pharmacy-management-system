using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Catalog.Infrastructure.ReferenceData;

namespace Pharmacy.Modules.Catalog.Infrastructure.Endpoints;

/// <summary>Manufacturers, active ingredients, dosage forms, categories and tax categories (US-03-01, US-03-02, US-03-03).</summary>
public static class ReferenceDataEndpoints
{
    private const string Read = "catalog.medicines.read";
    private const string Manage = "catalog.reference-data.manage";
    private const string ManageTax = "settings.organization.manage";

    public static IEndpointRouteBuilder MapReferenceDataEndpoints(this IEndpointRouteBuilder app)
    {
        foreach (var kind in ReferenceKind.All)
        {
            MapKind(app, kind);
        }

        MapCategories(app);
        MapTaxCategories(app);
        return app;
    }

    private static void MapKind(IEndpointRouteBuilder app, ReferenceKind kind)
    {
        var path = $"/api/v1/catalog/{kind.Route}";

        app.MapGet(path, async (string? q, bool? isActive, int? page, int? pageSize, HttpContext http, ReferenceDataService service, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            return paging.IsSuccess ? (await service.ListAsync(http.Actor(), kind, q, isActive, paging.Value!, ct)).ToResult() : http.Problem(paging.Error!);
        }).RequirePermission(Read);

        app.MapGet(path + "/{id:guid}", async (Guid id, HttpContext http, ReferenceDataService service, CancellationToken ct)
            => http.Reply(await service.GetAsync(http.Actor(), kind, id, ct), i => i.Etag)).RequirePermission(Read);

        app.MapPost(path, async (ReferenceInput input, HttpContext http, ReferenceDataService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), kind, input, ct), i => $"{path}/{i.Id}", i => i.Etag)).RequirePermission(Manage);

        app.MapPut(path + "/{id:guid}", async (Guid id, ReferenceInput input, HttpContext http, ReferenceDataService service, CancellationToken ct)
            => http.Reply(await service.UpdateAsync(http.Actor(), kind, id, input, http.IfMatch(), ct), i => i.Etag)).RequirePermission(Manage);

        app.MapPost(path + "/{id:guid}/deactivate", async (Guid id, HttpContext http, ReferenceDataService service, CancellationToken ct)
            => http.Reply(await service.SetActiveAsync(http.Actor(), kind, id, false, ct), i => i.Etag)).RequirePermission(Manage);

        app.MapPost(path + "/{id:guid}/reactivate", async (Guid id, HttpContext http, ReferenceDataService service, CancellationToken ct)
            => http.Reply(await service.SetActiveAsync(http.Actor(), kind, id, true, ct), i => i.Etag)).RequirePermission(Manage);

        app.MapDelete(path + "/{id:guid}", async (Guid id, HttpContext http, ReferenceDataService service, CancellationToken ct)
            => http.Reply(await service.DeleteAsync(http.Actor(), kind, id, ct))).RequirePermission(Manage);
    }

    private static void MapCategories(IEndpointRouteBuilder app)
    {
        const string path = "/api/v1/catalog/categories";

        app.MapGet(path, async (bool? isActive, int? page, int? pageSize, HttpContext http, CategoryService service, CancellationToken ct) =>
        {
            var paging = Paging.From(page, pageSize);
            return paging.IsSuccess ? (await service.ListAsync(http.Actor(), isActive, paging.Value!, ct)).ToResult() : http.Problem(paging.Error!);
        }).RequirePermission(Read);

        app.MapGet(path + "/tree", async (HttpContext http, CategoryService service, CancellationToken ct)
            => await service.TreeAsync(http.Actor(), ct)).RequirePermission(Read);

        app.MapGet(path + "/{id:guid}", async (Guid id, HttpContext http, CategoryService service, CancellationToken ct)
            => http.Reply(await service.GetAsync(http.Actor(), id, ct), c => c.Etag)).RequirePermission(Read);

        app.MapPost(path, async (CategoryInput input, HttpContext http, CategoryService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), input, ct), c => $"{path}/{c.Id}", c => c.Etag)).RequirePermission(Manage);

        app.MapPut(path + "/{id:guid}", async (Guid id, CategoryInput input, HttpContext http, CategoryService service, CancellationToken ct)
            => http.Reply(await service.UpdateAsync(http.Actor(), id, input, http.IfMatch(), ct), c => c.Etag)).RequirePermission(Manage);

        app.MapPost(path + "/{id:guid}/deactivate", async (Guid id, HttpContext http, CategoryService service, CancellationToken ct)
            => http.Reply(await service.SetActiveAsync(http.Actor(), id, false, ct), c => c.Etag)).RequirePermission(Manage);

        app.MapPost(path + "/{id:guid}/reactivate", async (Guid id, HttpContext http, CategoryService service, CancellationToken ct)
            => http.Reply(await service.SetActiveAsync(http.Actor(), id, true, ct), c => c.Etag)).RequirePermission(Manage);

        app.MapDelete(path + "/{id:guid}", async (Guid id, HttpContext http, CategoryService service, CancellationToken ct)
            => http.Reply(await service.DeleteAsync(http.Actor(), id, ct))).RequirePermission(Manage);
    }

    private static void MapTaxCategories(IEndpointRouteBuilder app)
    {
        const string path = "/api/v1/catalog/tax-categories";

        // Not paged: an organization has a handful of tax categories.
        app.MapGet(path, async (HttpContext http, TaxCategoryService service, CancellationToken ct)
            => new { items = await service.ListAsync(http.Actor(), ct) }).RequirePermission(Read);

        app.MapGet(path + "/{id:guid}", async (Guid id, HttpContext http, TaxCategoryService service, CancellationToken ct)
            => http.Reply(await service.GetAsync(http.Actor(), id, ct), c => c.Etag)).RequirePermission(Read);

        app.MapPost(path, async (TaxCategoryInput input, HttpContext http, TaxCategoryService service, CancellationToken ct)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), input, ct), c => $"{path}/{c.Id}", c => c.Etag)).RequirePermission(ManageTax);

        app.MapPut(path + "/{id:guid}", async (Guid id, TaxCategoryInput input, HttpContext http, TaxCategoryService service, CancellationToken ct)
            => http.Reply(await service.UpdateAsync(http.Actor(), id, input, http.IfMatch(), ct), c => c.Etag)).RequirePermission(ManageTax);

        app.MapPost(path + "/{id:guid}/deactivate", async (Guid id, HttpContext http, TaxCategoryService service, CancellationToken ct)
            => http.Reply(await service.DeactivateAsync(http.Actor(), id, ct), c => c.Etag)).RequirePermission(ManageTax);

        app.MapPost(path + "/{id:guid}/set-default", async (Guid id, HttpContext http, TaxCategoryService service, CancellationToken ct)
            => http.Reply(await service.SetDefaultAsync(http.Actor(), id, ct), c => c.Etag)).RequirePermission(ManageTax);
    }
}
