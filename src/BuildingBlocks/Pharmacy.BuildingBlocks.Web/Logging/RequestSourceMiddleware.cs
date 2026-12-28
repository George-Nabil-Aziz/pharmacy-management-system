using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Application;

namespace Pharmacy.BuildingBlocks.Web.Logging;

/// <summary>Remembers address and browser of the caller for the audit entries of this request.</summary>
public sealed class RequestSourceMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        RequestSource.Current = Of(context);
        await next(context);
    }

    public static RequestSource Of(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var ip = context.Connection.RemoteIpAddress;
        var userAgent = context.Request.Headers.UserAgent.ToString();
        return new RequestSource(ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip, userAgent.Length == 0 ? null : userAgent);
    }
}
