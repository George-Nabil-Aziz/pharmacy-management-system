using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

namespace Pharmacy.Host;

/// <summary>Lock timeouts, and deadlocks that repeat, are temporary: the client gets 503 and may retry (DATABASE-DESIGN §8.4).</summary>
public sealed class DatabaseExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure } busy)
        {
            return false;
        }

        httpContext.Response.Headers.RetryAfter = "1";
        await Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The data is busy. Please try again.",
            extensions: new Dictionary<string, object?> { ["code"] = busy.SqlState == PostgresErrorCodes.LockNotAvailable ? "COMMON.LOCK_TIMEOUT" : "COMMON.TRANSIENT_CONFLICT", ["traceId"] = httpContext.TraceIdentifier }).ExecuteAsync(httpContext);
        return true;
    }
}
