using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.BuildingBlocks.Web;

/// <summary>For imports and exports, which cost the server far more than other requests (SPEC-04 §17).</summary>
public static class HourlyLimit
{
    private static readonly Error Exceeded = new("COMMON.RATE_LIMITED", "Too many attempts. Please wait and try again.", ErrorKind.TooManyRequests);

    /// <summary>Lets a user call this endpoint 10 times an hour, or as often as the configuration under <c>RateLimits</c> says.</summary>
    public static RouteHandlerBuilder LimitPerUserAndHour(this RouteHandlerBuilder endpoint, string setting = "FilesPerUserPerHour", int standard = 10) => endpoint.AddEndpointFilterFactory((context, next) =>
    {
        // In the memory of the one process, like the other limits (D-07). One for each endpoint and running application.
        var permits = context.ApplicationServices.GetRequiredService<IConfiguration>().GetValue("RateLimits:" + setting, standard);
        var limiter = PartitionedRateLimiter.Create<Guid, Guid>(user => RateLimitPartition.GetFixedWindowLimiter(user,
            _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromHours(1) }));
        return async invocation =>
        {
            var http = invocation.HttpContext;
            using var lease = limiter.AttemptAcquire(http.Actor().UserId);
            if (lease.IsAcquired)
            {
                return await next(invocation);
            }

            var wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var after) ? after : TimeSpan.FromHours(1);
            http.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            return http.Problem(Exceeded);
        };
    });
}
