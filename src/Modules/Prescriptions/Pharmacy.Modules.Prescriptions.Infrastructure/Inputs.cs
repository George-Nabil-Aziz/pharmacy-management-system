using System.Text.Json;
using System.Text.Json.Nodes;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <summary>Collects every invalid field of a request.</summary>
internal sealed class FieldErrors
{
    private readonly List<(string Field, string Code)> _errors = [];

    public void AddIf(bool invalid, string field, string code)
    {
        if (invalid)
        {
            _errors.Add((field, code));
        }
    }

    public void MaxLength(string field, string? value, int maxLength) => AddIf(value?.Length > maxLength, field, "PRESCRIPTIONS.FIELD_TOO_LONG");

    public Error? ToError() => _errors.Count == 0 ? null : Errors.Validation([.. _errors]);
}

internal static class Text
{
    /// <summary>Trimmed text; empty becomes null.</summary>
    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

internal static class PatchBody
{
    /// <summary>
    /// The current values with the properties of a PATCH body on top: a property that is not sent stays as it is, and null
    /// clears it. A property that <typeparamref name="T"/> does not have cannot be changed.
    /// </summary>
    public static Result<T> Apply<T>(T current, JsonObject changes)
    {
        try
        {
            var merged = JsonSerializer.SerializeToNode(current, JsonSerializerOptions.Web)!.AsObject();
            var readOnly = changes.Where(c => !merged.ContainsKey(c.Key)).Select(c => (c.Key, "PRESCRIPTIONS.FIELD_READ_ONLY")).ToArray();
            if (readOnly.Length > 0)
            {
                return Result<T>.Failure(Errors.Validation(readOnly));
            }

            foreach (var (name, value) in changes)
            {
                merged[name] = value?.DeepClone();
            }

            return Result<T>.Success(merged.Deserialize<T>(JsonSerializerOptions.Web)!);
        }
        catch (JsonException ex) // a value of the wrong type
        {
            return Result<T>.Failure(Errors.Validation((ex.Path?.Replace("$.", "", StringComparison.Ordinal) ?? "body", "COMMON.VALUE_INVALID")));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) // half of a surrogate pair, or a property twice: the body is only decoded here
        {
            return Result<T>.Failure(Errors.Validation(("body", "COMMON.VALUE_INVALID")));
        }
    }
}
