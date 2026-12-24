using Microsoft.AspNetCore.Http;

namespace Pharmacy.BuildingBlocks.Web;

/// <summary>
/// Browser headers of every API answer (SECURITY-ARCHITECTURE §10.1). An endpoint may set its own value first. The files of
/// the web application are served by the web server, which sets the headers for them (DEPLOYMENT-ARCHITECTURE §4.1).
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    private static readonly (string Name, string Value)[] Headers =
    [
        ("Content-Security-Policy", "default-src 'none'; frame-ancestors 'none'"), // an answer is data, never a page
        ("X-Content-Type-Options", "nosniff"),
        ("X-Frame-Options", "DENY"),
        ("Referrer-Policy", "no-referrer"),
        ("Cross-Origin-Resource-Policy", "same-origin"),
        ("Cross-Origin-Opener-Policy", "same-origin"),
        ("Cache-Control", "no-store"),
    ];

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // At the start of the answer, because the exception handler clears what was set before.
        context.Response.OnStarting(() =>
        {
            foreach (var (name, value) in Headers)
            {
                context.Response.Headers.TryAdd(name, value);
            }

            if (context.Request.IsHttps)
            {
                context.Response.Headers.TryAdd("Strict-Transport-Security", "max-age=31536000; includeSubDomains");
            }

            return Task.CompletedTask;
        });
        return next(context);
    }
}
