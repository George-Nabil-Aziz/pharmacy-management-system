namespace Pharmacy.Modules.Inventory.Contracts;

/// <summary>The names are those of <c>ErrorKind</c>, so a caller converts them by name.</summary>
public enum StockFailureKind
{
    Validation,
    Forbidden,
    NotFound,
    Conflict,
    Unprocessable,
}

/// <summary>
/// Why a stock operation was refused. Nothing of it may stay: the caller answers with this error and rolls its transaction
/// back.
/// </summary>
public sealed record StockFailure(
    string Code, string Message, StockFailureKind Kind, IReadOnlyDictionary<string, string[]>? FieldErrors = null, IReadOnlyDictionary<string, object?>? Extensions = null);
