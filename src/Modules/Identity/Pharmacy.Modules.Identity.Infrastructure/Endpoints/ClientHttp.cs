using System.Globalization;
using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

internal static class ClientHttp
{
    public static string ClientIp(this HttpContext http) => RequestSource.Current?.IpAddress?.ToString() ?? "unknown";

    /// <summary>429 with the <c>Retry-After</c> header.</summary>
    public static IResult RateLimited(this HttpContext http, TimeSpan wait)
    {
        http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        return http.Problem(new Error("COMMON.RATE_LIMITED", "Too many attempts. Please wait and try again.", ErrorKind.TooManyRequests));
    }
}
