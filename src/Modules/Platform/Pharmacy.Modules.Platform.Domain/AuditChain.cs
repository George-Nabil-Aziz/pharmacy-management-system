using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pharmacy.Modules.Platform.Domain;

/// <summary>What of an audit entry is protected by its hash: every stored column.</summary>
/// <param name="Before">JSON, as in the database.</param>
/// <param name="IpAddress">As PostgreSQL writes an <c>inet</c> as text, with its mask.</param>
public sealed record SealedContent(
    Guid Id, Guid OrganizationId, Guid? BranchId, string EventCode, string ActorType, Guid? ActorUserId, string EntityType, Guid EntityId,
    string? Before, string? After, string? IpAddress, string? UserAgent, string CorrelationId, DateTime OccurredAt);

/// <summary>
/// The hash of an audit entry (SPEC-10 §8.5): SHA-256 of the entry as canonical JSON, followed by the hash of the entry before it.
/// It has to give the same result for ever, also after an update of .NET, so nothing here depends on the settings of a JSON library.
/// </summary>
public static class AuditChain
{
    /// <summary>Previous hash of the first entry.</summary>
    public static readonly string Genesis = new('0', 64);

    public static string Hash(SealedContent entry, long sequence, string previousHash)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(entry, sequence) + previousHash)));

    /// <summary>
    /// Names in alphabetical order, no spaces, nulls included, times in UTC with six decimals. Numbers inside the changes stay as they are
    /// written. In texts only quotation marks, backslashes and control characters are escaped.
    /// </summary>
    public static string Canonical(SealedContent entry, long sequence)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var text = new StringBuilder(512);
        Field("actorType", entry.ActorType);
        Field("actorUserId", entry.ActorUserId?.ToString("D"));
        Json("after", entry.After);
        Json("before", entry.Before);
        Field("branchId", entry.BranchId?.ToString("D"));
        Field("chainKey", entry.OrganizationId.ToString("D"));
        Raw("chainSequence", sequence.ToString(CultureInfo.InvariantCulture));
        Field("correlationId", entry.CorrelationId);
        Field("entityId", entry.EntityId.ToString("D"));
        Field("entityType", entry.EntityType);
        Field("eventCode", entry.EventCode);
        Field("id", entry.Id.ToString("D"));
        Field("ipAddress", entry.IpAddress);
        Field("occurredAt", entry.OccurredAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.ffffffZ", CultureInfo.InvariantCulture));
        Field("organizationId", entry.OrganizationId.ToString("D"));
        Field("userAgent", entry.UserAgent);
        return text.Append('}').ToString();

        void Name(string name) => text.Append(text.Length == 0 ? '{' : ',').Append('"').Append(name).Append("\":");

        void Raw(string name, string value)
        {
            Name(name);
            text.Append(value);
        }

        void Field(string name, string? value)
        {
            Name(name);
            AppendText(text, value);
        }

        void Json(string name, string? json)
        {
            Name(name);
            if (json is null)
            {
                text.Append("null");
                return;
            }

            using var document = JsonDocument.Parse(json);
            Append(text, document.RootElement);
        }
    }

    private static void Append(StringBuilder text, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                text.Append('{');
                var first = true;
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first) text.Append(',');
                    first = false;
                    AppendText(text, property.Name);
                    text.Append(':');
                    Append(text, property.Value);
                }

                text.Append('}');
                break;
            case JsonValueKind.Array:
                text.Append('[');
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    if (index++ > 0) text.Append(',');
                    Append(text, item);
                }

                text.Append(']');
                break;
            case JsonValueKind.String:
                AppendText(text, value.GetString());
                break;
            default:
                text.Append(value.GetRawText()); // numbers, true, false, null
                break;
        }
    }

    private static void AppendText(StringBuilder text, string? value)
    {
        if (value is null)
        {
            text.Append("null");
            return;
        }

        text.Append('"');
        foreach (var c in value)
        {
            if (c is '"' or '\\')
            {
                text.Append('\\').Append(c);
            }
            else if (c < ' ')
            {
                text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                text.Append(c);
            }
        }

        text.Append('"');
    }
}
