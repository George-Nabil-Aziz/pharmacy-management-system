using Microsoft.AspNetCore.Http;

namespace Pharmacy.Modules.Identity.Infrastructure.Endpoints;

/// <param name="PerUserPerMinute">Configuration key <c>RateLimits:RequestsPerUserPerMinute</c>.</param>
public sealed record RequestLimitOptions(int PerUserPerMinute);

/// <summary>General limit of a signed-in user over all endpoints (API-DESIGN §10). It needs only the token, so a flood does not reach the database.</summary>
public sealed class UserRateLimitMiddleware(RequestDelegate next, AttemptLimiter limiter, RequestLimitOptions options)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.User.FindFirst("sub")?.Value is { } userId && limiter.Request(userId, options.PerUserPerMinute) is { } wait
            ? context.RateLimited(wait).ExecuteAsync(context)
            : next(context);
    }
}
