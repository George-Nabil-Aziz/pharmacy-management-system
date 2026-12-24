using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.BuildingBlocks.Tests;

public class ProblemDetailsMappingTests
{
    [Theory]
    [InlineData(ErrorKind.Validation, 400)]
    [InlineData(ErrorKind.Forbidden, 403)]
    [InlineData(ErrorKind.NotFound, 404)]
    [InlineData(ErrorKind.Conflict, 409)]
    [InlineData(ErrorKind.PreconditionFailed, 412)]
    [InlineData(ErrorKind.Unprocessable, 422)]
    [InlineData(ErrorKind.PreconditionRequired, 428)]
    [InlineData(ErrorKind.Unauthenticated, 401)]
    [InlineData(ErrorKind.Locked, 423)]
    [InlineData(ErrorKind.TooManyRequests, 429)]
    [InlineData(ErrorKind.Unavailable, 503)]
    public void Maps_error_kind_to_http_status(ErrorKind kind, int expected)
        => ProblemDetailsMapping.StatusFor(kind).Should().Be(expected);

    [Fact]
    public void Problem_contains_code_traceId_and_field_errors()
    {
        var ctx = new DefaultHttpContext { TraceIdentifier = "trace-1" };
        ctx.Request.Headers.AcceptLanguage = "en";
        var error = new Error("COMMON.VALIDATION_FAILED", "Validation failed", ErrorKind.Validation,
            new Dictionary<string, string[]> { ["quantity"] = ["COMMON.MUST_BE_POSITIVE"] });

        var problem = ProblemDetailsMapping.ToProblem(error, ctx);

        problem.Status.Should().Be(400);
        problem.Title.Should().Be("Some fields are not valid. Check them and try again.");
        problem.Extensions["code"].Should().Be("COMMON.VALIDATION_FAILED");
        problem.Extensions["traceId"].Should().Be("trace-1");
        problem.Extensions.Should().ContainKey("errors");
    }

    [Theory] // FR-10-049: default Arabic, highest quality wins, other languages are skipped
    [InlineData(null, "ar")]
    [InlineData("ar-EG", "ar")]
    [InlineData("en-US,en;q=0.9,ar;q=0.8", "en")]
    [InlineData("fr-FR,fr;q=0.9,en;q=0.5,ar;q=0.6", "ar")]
    [InlineData("fr", "ar")]
    [InlineData("en;q=0", "ar")]
    [InlineData(";;,,not a header", "ar")]
    public void The_language_comes_from_the_request(string? header, string expected)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Headers.AcceptLanguage = header;

        ServerTexts.Language(ctx).Should().Be(expected);
    }

    [Fact] // FR-10-049: the code stays the same, only the text changes
    public void The_title_is_translated_and_an_unknown_code_keeps_its_own_message()
    {
        string? Title(string language, Error error)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Headers.AcceptLanguage = language;
            return ProblemDetailsMapping.ToProblem(error, ctx).Title;
        }

        var locked = new Error("IDENTITY.ACCOUNT_LOCKED", "Locked", ErrorKind.Locked, Extensions: new Dictionary<string, object?> { ["retryAfterSeconds"] = 601 });
        Title("en", locked).Should().Be("Too many failed attempts. Try again in 11 minutes.");
        Title("ar", locked).Should().Contain("11").And.Contain("دقيقة").And.NotContain("{");
        Title("ar", new Error("TEST.UNKNOWN", "Only in English", ErrorKind.Conflict)).Should().Be("Only in English");
    }

    [Fact]
    public void Problem_without_field_errors_has_no_errors_extension()
    {
        var ctx = new DefaultHttpContext { TraceIdentifier = "t" };

        var problem = ProblemDetailsMapping.ToProblem(new Error("COMMON.NOT_FOUND", "Not found", ErrorKind.NotFound), ctx);

        problem.Extensions.Should().NotContainKey("errors");
    }
}
