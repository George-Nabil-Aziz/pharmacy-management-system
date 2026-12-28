using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.BuildingBlocks.Web.Logging;

/// <summary>Who sent the request, and to which route. The authorization sets it as soon as it knows the user, also when it then refuses the request.</summary>
/// <param name="BranchId">Of the route; null for a branch that the organization does not have.</param>
public sealed record ActionLogSubject(Guid OrganizationId, Guid UserId, string RouteTemplate, Guid? BranchId)
{
    public static ActionLogSubject? Of(Actor actor, Endpoint endpoint, RouteValueDictionary route)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(route);
        return (endpoint as RouteEndpoint)?.RoutePattern.RawText is not { } template ? null
            : new ActionLogSubject(actor.OrganizationId, actor.UserId, "/" + template.Trim('/'),
                Guid.TryParse(route.GetValueOrDefault("branchId")?.ToString(), out var branch) && actor.OrganizationBranchIds.Contains(branch) ? branch : null);
    }
}

/// <summary>
/// Notes every POST, PUT, PATCH and DELETE of a signed-in user, also the refused and failed ones (US-10-06). It stands outside the
/// exception handler, so it sees the status that the user gets. Neither the body nor the address is read.
/// </summary>
public sealed class ActionLogMiddleware(RequestDelegate next, ActionLogBuffer buffer, TimeProvider clock)
{
    private const int MaxUserAgent = 512;

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var method = context.Request.Method;
        if (!(HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method)))
        {
            await next(context);
            return;
        }

        var (started, at) = (Stopwatch.GetTimestamp(), clock.GetUtcNow());
        try
        {
            await next(context);
        }
        finally
        {
            if (context.Features.Get<ActionLogSubject>() is { } subject)
            {
                var source = RequestSourceMiddleware.Of(context);
                buffer.Add(new ActionLogEntry(Guid.CreateVersion7(at), at, subject.OrganizationId, subject.BranchId, subject.UserId, method.ToUpperInvariant(), subject.RouteTemplate,
                    context.Response.StatusCode, (int)Math.Min(Stopwatch.GetElapsedTime(started).TotalMilliseconds, int.MaxValue), context.TraceIdentifier, source.IpAddress, Cut(source.UserAgent)));
            }
        }
    }

    /// <summary>The database refuses half of a surrogate pair.</summary>
    private static string? Cut(string? text)
        => text is null || text.Length <= MaxUserAgent ? text : text[..(char.IsHighSurrogate(text[MaxUserAgent - 1]) ? MaxUserAgent - 1 : MaxUserAgent)];
}
