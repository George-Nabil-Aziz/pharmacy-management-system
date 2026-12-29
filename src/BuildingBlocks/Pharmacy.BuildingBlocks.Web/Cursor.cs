using System.Buffers.Text;
using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Pharmacy.BuildingBlocks.Domain;

namespace Pharmacy.BuildingBlocks.Web;

/// <summary>
/// Position in a list ordered by time and id, newest first (API-DESIGN §7). The client gets it as opaque text. Continue with
/// <c>(created_at, id) &lt; (@at, @id)</c>, so rows added in the meantime cause no duplicate and no gap.
/// </summary>
public sealed record Cursor(DateTimeOffset At, Guid Id)
{
    public override string ToString() => Base64Url.EncodeToString(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{At.UtcTicks}|{Id:N}")));

    /// <summary>The cursor of the request; the value is null when the request has none (first page).</summary>
    /// <param name="field">Name of the parameter, for the error.</param>
    public static Result<Cursor?> From(string? text, string field = "cursor")
    {
        if (string.IsNullOrEmpty(text))
        {
            return Result<Cursor?>.Success(null);
        }

        if (Base64Url.IsValid(text)
            && Encoding.ASCII.GetString(Base64Url.DecodeFromChars(text)).Split('|') is [var ticks, var id]
            && long.TryParse(ticks, CultureInfo.InvariantCulture, out var value) && value >= 0 && value <= DateTime.MaxValue.Ticks
            && Guid.TryParseExact(id, "N", out var guid))
        {
            return Result<Cursor?>.Success(new Cursor(new DateTimeOffset(value, TimeSpan.Zero), guid));
        }

        return Result<Cursor?>.Failure(Errors.Validation((field, "COMMON.CURSOR_INVALID")));
    }
}

/// <summary>One page of a cursor list; <see cref="NextCursor"/> is null on the last page.</summary>
public sealed record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor)
{
    /// <summary>Builds the page from up to <paramref name="limit"/> + 1 rows: the extra row only tells that there is a next page.</summary>
    public static CursorPage<T> From(IReadOnlyList<T> rows, int limit, Func<T, Cursor> cursorOf)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(cursorOf);
        return rows.Count <= limit ? new CursorPage<T>(rows, null) : new CursorPage<T>([.. rows.Take(limit)], cursorOf(rows[limit - 1]).ToString());
    }

    public IResult ToResult() => Results.Ok(new { items = Items, nextCursor = NextCursor });
}
