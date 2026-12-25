using Microsoft.AspNetCore.Diagnostics;
using Npgsql;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Host;

/// <summary>
/// Lock timeouts, and deadlocks that repeat, are temporary: the client gets 503 and may retry (DATABASE-DESIGN §8.4). A failed
/// audit entry has a code of its own, because it means that nobody can work until it is repaired (US-10-01-AC2).
/// </summary>
public sealed partial class DatabaseExceptionHandler(ILogger<DatabaseExceptionHandler> logger) : IExceptionHandler
{
    private static readonly Error LockTimeout = new("COMMON.LOCK_TIMEOUT", "The data is busy. Please try again.", ErrorKind.Unavailable);
    private static readonly Error TransientConflict = new("COMMON.TRANSIENT_CONFLICT", "The data is busy. Please try again.", ErrorKind.Unavailable);
    private static readonly Error AuditFailed = new("AUDIT.WRITE_FAILED", "The change was not saved because it could not be recorded in the audit log.", ErrorKind.Internal);

    // PostgreSQL stores no NUL character; no field accepts one, so it is not checked field by field.
    private static readonly Error ImpossibleCharacter = new("COMMON.VALIDATION_FAILED", "The request contains a character that cannot be stored.", ErrorKind.Validation);

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var error = exception switch
        {
            PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable } => LockTimeout,
            PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure } => TransientConflict,
            PostgresException { SqlState: PostgresErrorCodes.CharacterNotInRepertoire or PostgresErrorCodes.UntranslatableCharacter } => ImpossibleCharacter,
            AuditWriteException => AuditFailed,
            _ => null,
        };
        if (error is null)
        {
            return false;
        }

        // Since .NET 10 the framework no longer logs an exception that a handler answered.
        if (error == AuditFailed)
        {
            LogAuditFailed(logger, exception);
        }

        if (error.Kind == ErrorKind.Unavailable)
        {
            httpContext.Response.Headers.RetryAfter = "1";
        }

        await httpContext.Problem(error).ExecuteAsync(httpContext);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The audit log cannot be written. Changes are refused until this is repaired")]
    private static partial void LogAuditFailed(ILogger logger, Exception exception);
}
