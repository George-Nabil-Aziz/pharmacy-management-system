using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Organization.Infrastructure.Settings;

namespace Pharmacy.Modules.Organization.Infrastructure;

/// <param name="Values">Setting key and new value; settings that are not listed stay as they are.</param>
public sealed record SettingsRequest(IReadOnlyDictionary<string, JsonElement>? Values);

/// <summary>Organization and branch profiles (SPEC-02 §10.1) and settings (SPEC-10 §10).</summary>
internal static class OrganizationEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/organization", async (HttpContext http, OrganizationService service)
            => http.Reply(Result<OrganizationProfile>.Success(await service.GetAsync(http.Actor().OrganizationId, http.RequestAborted)), o => o.ETag)).RequirePermission("org.organization.read");
        api.MapPut("/organization", async (OrganizationRequest request, HttpContext http, OrganizationService service)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(http.Actor(), request, etag, http.RequestAborted), o => o.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission("org.organization.update");

        api.MapGet("/branches", async (string? status, int? page, int? pageSize, HttpContext http, BranchService service) =>
        {
            var paging = Paging.From(page, pageSize);
            return paging.IsSuccess ? (await service.ListAsync(http.Actor(), status, paging.Value!, http.RequestAborted)).ToResult() : http.Problem(paging.Error!);
        }).RequirePermission("org.branches.read");
        api.MapPost("/branches", async (BranchRequest request, HttpContext http, BranchService service)
            => http.ReplyCreated(await service.CreateAsync(http.Actor(), request, http.RequestAborted), b => $"/api/v1/branches/{b.Id}", b => b.ETag)).RequirePermission("org.branches.create");
        api.MapGet("/branches/{branchId}", async (Guid branchId, HttpContext http, BranchService service)
            => http.Reply(Result<BranchProfile>.Success(await service.GetAsync(http.Actor().OrganizationId, branchId, http.RequestAborted)), b => b.ETag)).RequirePermission("org.branches.read");
        api.MapPut("/branches/{branchId}", async (Guid branchId, BranchRequest request, HttpContext http, BranchService service)
            => http.IfMatch() is { } etag
                ? http.Reply(await service.UpdateAsync(http.Actor(), branchId, request, etag, http.RequestAborted), b => b.ETag)
                : http.Problem(Errors.PreconditionRequired)).RequirePermission("org.branches.update");

        api.MapGet("/branches/{branchId}/document-sequences", async (Guid branchId, int? year, HttpContext http, DocumentNumbers.DocumentSequences sequences)
            => http.Reply(await sequences.ListAsync(http.Actor(), branchId, year, http.RequestAborted))).RequirePermission("settings.branch.manage");

        api.MapGet("/settings/definitions", () => Results.Ok(SettingsRegistry.All.Values.Select(d
            => new { d.Key, Scope = d.Scope.ToString(), Type = d.Type.ToString(), d.Default, d.Min, d.Max, d.MaxLength, d.Values, d.Optional, d.MinuteStep }))).RequireSignedIn();
        api.MapGet("/settings/organization", (HttpContext http, SettingsService service) => ViewAsync(http, service, null)).RequireSignedIn();
        api.MapPatch("/settings/organization", (SettingsRequest request, HttpContext http, SettingsService service)
            => UpdateAsync(http, service, null, request)).RequirePermission("settings.organization.manage");
        api.MapGet("/branches/{branchId}/settings", (Guid branchId, HttpContext http, SettingsService service) => ViewAsync(http, service, branchId)).RequireSignedIn();
        api.MapPatch("/branches/{branchId}/settings", (Guid branchId, SettingsRequest request, HttpContext http, SettingsService service)
            => UpdateAsync(http, service, branchId, request)).RequirePermission("settings.branch.manage");
        api.MapDelete("/branches/{branchId}/settings/{key}", async (Guid branchId, string key, HttpContext http, SettingsService service)
            => http.Reply(await service.RemoveOverrideAsync(http.Actor(), branchId, key, http.RequestAborted))).RequirePermission("settings.branch.manage");
    }

    private static async Task<IResult> ViewAsync(HttpContext http, SettingsService service, Guid? branchId)
        => http.Reply(Result<SettingsView>.Success(await service.ViewAsync(http.Actor().OrganizationId, branchId, http.RequestAborted)), v => v.ETag);

    private static async Task<IResult> UpdateAsync(HttpContext http, SettingsService service, Guid? branchId, SettingsRequest request)
        => http.IfMatch() is { } etag
            ? http.Reply(await service.UpdateAsync(http.Actor(), branchId, request.Values, etag, http.RequestAborted), v => v.ETag)
            : http.Problem(Errors.PreconditionRequired);
}
