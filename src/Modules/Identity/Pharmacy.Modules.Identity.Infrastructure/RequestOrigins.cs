using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Protects the two endpoints that work with the refresh cookie alone against forged requests of other sites (ADR-005 §4.4):
/// a header that a form or image cannot send, and an <c>Origin</c> (or <c>Referer</c>) that is the web application: the
/// address in <c>App:PublicUrl</c>, or the host that the request itself was sent to.
/// </summary>
public sealed class RequestOrigins(string publicUrl)
{
    private static readonly Error OriginRefused = new("IDENTITY.ORIGIN_NOT_ALLOWED", "The request did not come from the application.", ErrorKind.Forbidden);

    private readonly string? _publicOrigin = OriginOf(publicUrl);

    public Error? Refusal(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrEmpty(request.Headers.XRequestedWith))
        {
            return Errors.Validation(("X-Requested-With", "COMMON.REQUIRED"));
        }

        var sent = request.Headers.Origin.Count > 0 ? request.Headers.Origin.ToString() : request.Headers.Referer.ToString();
        var allowed = OriginOf(sent) is { } origin
            && (string.Equals(origin, _publicOrigin, StringComparison.OrdinalIgnoreCase) || string.Equals(new Uri(origin).Authority, HostOf(request), StringComparison.OrdinalIgnoreCase));
        return allowed ? null : OriginRefused;
    }

    // Uri leaves the default port out, so it is removed from the Host header too.
    private static string HostOf(HttpRequest request)
        => Uri.TryCreate($"{request.Scheme}://{request.Host.Value}", UriKind.Absolute, out var uri) ? uri.Authority : "";

    private static string? OriginOf(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri.GetLeftPart(UriPartial.Authority) : null;
}
