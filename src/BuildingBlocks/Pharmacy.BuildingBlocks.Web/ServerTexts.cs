using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Web;

/// <summary>
/// Arabic and English texts for the answers of the server (FR-10-049). They are the files of the web application
/// (<c>web/src/locales</c>), embedded in this assembly, so there is one text for one code.
/// </summary>
public static class ServerTexts
{
    private static readonly FrozenDictionary<string, FrozenDictionary<string, string>> Files =
        new[] { "ar.errors", "en.errors", "ar.auditEvents", "en.auditEvents" }.ToFrozenDictionary(n => n, n => Read(n));

    /// <summary>Notifications have a title and a body each, so their file has two levels.</summary>
    private static readonly FrozenDictionary<string, JsonElement> Notifications = new[] { "ar", "en" }.ToFrozenDictionary(l => l, l => Read<JsonElement>($"{l}.notifications"));

    /// <summary><c>ar</c> or <c>en</c> from <c>Accept-Language</c>; Arabic when it asks for neither.</summary>
    public static string Language(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Request.GetTypedHeaders().AcceptLanguage.Where(l => l.Quality is not 0).OrderByDescending(l => l.Quality ?? 1)
            .Select(l => l.Value.Value?.Split('-')[0].ToLowerInvariant()).FirstOrDefault(l => l is "ar" or "en") ?? "ar";
    }

    /// <summary>The message of the error in the language of the request, or its own English message when the code has no text.</summary>
    public static string Message(HttpContext context, Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (!Files[$"{Language(context)}.errors"].TryGetValue(error.Code, out var text))
        {
            return error.Message;
        }

        // The only text with a value (IDENTITY.ACCOUNT_LOCKED).
        return error.Extensions?.GetValueOrDefault("retryAfterSeconds") is int seconds
            ? text.Replace("{{minutes}}", ((seconds + 59) / 60).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            : text;
    }

    /// <summary>The name of an audit event (SPEC-10 §8.3); the code itself when it has none.</summary>
    public static string AuditEvent(string language, string code) => Files[$"{language}.auditEvents"].GetValueOrDefault(code, code);

    /// <summary>The name of a type of notifications (SPEC-10 §8.2).</summary>
    /// <param name="key">As in <c>notifications:{key}.title</c>.</param>
    public static string NotificationTitle(string language, string key) => Notifications[language].GetProperty(key).GetProperty("title").GetString()!;

    private static FrozenDictionary<string, string> Read(string name) => Read<Dictionary<string, string>>(name).ToFrozenDictionary(StringComparer.Ordinal);

    private static T Read<T>(string name)
    {
        using var stream = typeof(ServerTexts).Assembly.GetManifestResourceStream($"{name}.json")!;
        return JsonSerializer.Deserialize<T>(stream)!;
    }
}
