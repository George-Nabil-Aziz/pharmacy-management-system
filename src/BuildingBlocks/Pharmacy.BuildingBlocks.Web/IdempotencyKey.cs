using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web.Authorization;

namespace Pharmacy.BuildingBlocks.Web;

public static class IdempotencyKey
{
    private static readonly Error Required = new("COMMON.IDEMPOTENCY_KEY_REQUIRED", "The Idempotency-Key header must be a UUID.", ErrorKind.Validation);

    /// <summary>
    /// The endpoint needs a UUID <c>Idempotency-Key</c> header (API-DESIGN §9). The handler must pass
    /// <see cref="IdempotentRequest"/> to its service, and the service must use <c>db.TransactOnceAsync</c>: that is where
    /// the operation is protected, in its own transaction. This method only checks the header and hashes the request.
    /// </summary>
    public static TBuilder RequireIdempotencyKey<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        // Wraps the whole handler instead of adding an endpoint filter, because filters run after the body was read.
        builder.Add(endpoint =>
        {
            var next = endpoint.RequestDelegate!;
            var name = $"{endpoint.Metadata.OfType<IHttpMethodMetadata>().FirstOrDefault()?.HttpMethods[0]} {(endpoint as RouteEndpointBuilder)?.RoutePattern.RawText}";
            endpoint.RequestDelegate = async http =>
            {
                if (!Guid.TryParse(http.Request.Headers["Idempotency-Key"], out var key))
                {
                    await http.Problem(Required).ExecuteAsync(http);
                    return;
                }

                byte[] hash;
                try
                {
                    hash = await HashAsync(http.Request, http.RequestAborted);
                }
                catch (BadHttpRequestException ex)
                {
                    http.Response.StatusCode = ex.StatusCode; // larger than the web server accepts, or cut off; the body with the code follows
                    return;
                }

                var actor = http.Actor();
                var request = new IdempotentRequest(actor.OrganizationId, actor.UserId, key, name, hash);
                http.Features.Set(request);
                http.Response.OnStarting(() =>
                {
                    if (request.Replayed)
                    {
                        http.Response.Headers["Idempotency-Replayed"] = "true";
                    }

                    return Task.CompletedTask;
                });
                await next(http);
            };
        });
        return builder;
    }

    /// <summary>The key and hash of the current request; only on endpoints with <see cref="RequireIdempotencyKey"/>.</summary>
    public static IdempotentRequest IdempotentRequest(this HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.Features.Get<IdempotentRequest>() ?? throw new InvalidOperationException("The endpoint must call RequireIdempotencyKey().");
    }

    // The body is hashed as sent: a client repeats the same bytes when it retries. If-Match is not part of the hash.
    private static async Task<byte[]> HashAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        request.EnableBuffering();
        var body = Convert.ToHexString(await SHA256.HashDataAsync(request.Body, cancellationToken));
        request.Body.Position = 0;
        return SHA256.HashData(Encoding.UTF8.GetBytes($"{request.Method} {request.Path}{request.QueryString}\n{body}"));
    }
}
