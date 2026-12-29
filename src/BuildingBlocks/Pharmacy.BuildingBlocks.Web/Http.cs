using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Web;

/// <summary>Standard list response (API-DESIGN §7).</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, int PageNumber, int PageSize, long TotalCount)
{
    public IResult ToResult() => Results.Ok(new { items = Items, page = PageNumber, pageSize = PageSize, totalCount = TotalCount });
}

/// <summary>Validated <c>page</c> and <c>pageSize</c> query values (defaults 1 and 25, at most 100).</summary>
public sealed record Paging(int Number, int Size)
{
    public int Offset => (Number - 1) * Size;

    public static Result<Paging> From(int? page, int? pageSize)
        => page is < 1 or > 1_000_000 || pageSize is < 1 or > 100
            ? Result<Paging>.Failure(Errors.Validation(("page", "COMMON.PAGING_INVALID")))
            : Result<Paging>.Success(new Paging(page ?? 1, pageSize ?? 25));
}

/// <summary>Errors every module uses.</summary>
public static class Errors
{
    public static Error Concurrency { get; } = new("COMMON.CONCURRENCY_CONFLICT", "The record was changed by someone else. Reload it and try again.", ErrorKind.PreconditionFailed);

    public static Error PreconditionRequired { get; } = new("COMMON.PRECONDITION_REQUIRED", "The If-Match header is required.", ErrorKind.PreconditionRequired);

    /// <summary>400 with one or more codes per field.</summary>
    public static Error Validation(params (string Field, string Code)[] errors)
        => new("COMMON.VALIDATION_FAILED", "Some fields are not valid.", ErrorKind.Validation,
            errors.GroupBy(e => e.Field).ToDictionary(g => g.Key, g => g.Select(e => e.Code).Distinct().ToArray()));
}

public static class HttpResults
{
    /// <summary>Method and route pattern, for the access log of medical data: it holds no ids.</summary>
    public static string EndpointName(this HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return $"{http.Request.Method} {(http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText}";
    }

    /// <summary>The <c>If-Match</c> value, or null when the header is missing (answer with <see cref="Errors.PreconditionRequired"/>).</summary>
    public static string? IfMatch(this HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        var value = http.Request.Headers.IfMatch.ToString();
        return value.Length == 0 ? null : value;
    }

    public static IResult Problem(this HttpContext http, Error error) => ProblemDetailsMapping.ToHttpResult(error, http);

    /// <summary>200 with the value (and its ETag), or the problem response of the failure.</summary>
    public static IResult Reply<T>(this HttpContext http, Result<T> result, Func<T, string>? etag = null)
        => Reply(http, result, etag, value => Results.Ok(value));

    /// <summary>201 with the Location of the new resource.</summary>
    public static IResult ReplyCreated<T>(this HttpContext http, Result<T> result, Func<T, string> location, Func<T, string>? etag = null)
        => Reply(http, result, etag, value => Results.Created(location(value), value));

    /// <summary>204, or the problem response of the failure.</summary>
    public static IResult Reply(this HttpContext http, Result result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.IsSuccess ? Results.NoContent() : http.Problem(result.Error!);
    }

    private static IResult Reply<T>(HttpContext http, Result<T> result, Func<T, string>? etag, Func<T, IResult> success)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(result);
        if (!result.IsSuccess)
        {
            return http.Problem(result.Error!);
        }

        if (etag is not null)
        {
            http.Response.Headers.ETag = etag(result.Value!);
        }

        return success(result.Value!);
    }
}
