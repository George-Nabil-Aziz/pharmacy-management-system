namespace Pharmacy.BuildingBlocks.Domain;

/// <summary>Category of a failure; the web layer maps it to an HTTP status (API-DESIGN §4).</summary>
public enum ErrorKind
{
    Validation,
    Forbidden,
    NotFound,
    Conflict,
    Gone,
    PreconditionFailed,
    PreconditionRequired,
    Unprocessable,
    Unauthenticated,
    Locked,
    TooManyRequests,
    Unavailable,
    PayloadTooLarge,
    UnsupportedMediaType,
    MethodNotAllowed,
    Internal,
}

/// <summary>A domain/application error with a stable machine-readable <see cref="Code"/> (MODULE.ERROR_NAME).</summary>
public sealed record Error(
    string Code,
    string Message,
    ErrorKind Kind,
    IReadOnlyDictionary<string, string[]>? FieldErrors = null,
    IReadOnlyDictionary<string, object?>? Extensions = null);
