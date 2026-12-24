using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record LoginAttemptRow(Guid Id, DateTime OccurredAt, string? IpAddress, string? UserAgent, string Outcome, string? FailureCode);

public sealed record LoginAttemptPage(IReadOnlyList<LoginAttemptRow> Items, string? NextCursor);

/// <summary>Login attempts of a user, newest first (US-01-07-AC7).</summary>
public sealed class LoginHistory(Db db, TimeProvider clock)
{
    /// <param name="cursor">Id of the last attempt of the previous page.</param>
    public async Task<Result<LoginAttemptPage>> ListAsync(Actor actor, Guid userId, int? limit, string? cursor, CancellationToken cancellationToken)
    {
        var size = limit ?? 25;
        if (size is < 1 or > 100)
        {
            return Result<LoginAttemptPage>.Failure(Errors.Validation(("limit", "COMMON.PAGING_INVALID")));
        }

        await using var s = await db.OpenAsync(cancellationToken);
        var user = UserAccess.CheckManaged(actor, await UserAccess.FindAsync(s, actor.OrganizationId, userId, clock.GetUtcNow().UtcDateTime), allowSelf: true);
        if (!user.IsSuccess)
        {
            return Result<LoginAttemptPage>.Failure(user.Error!);
        }

        Guid? after = null;
        if (cursor is not null)
        {
            if (!Guid.TryParse(cursor, out var id) || await s.ScalarAsync<int>("SELECT 1 FROM identity.login_attempts WHERE id = @id AND user_id = @u", ("id", id), ("u", userId)) == 0)
            {
                return Result<LoginAttemptPage>.Failure(Errors.Validation(("cursor", "COMMON.CURSOR_INVALID")));
            }

            after = id;
        }

        var rows = await s.QueryAsync("""
            SELECT id, occurred_at, ip_address, user_agent, outcome, failure_code FROM identity.login_attempts
            WHERE user_id = @u AND (@after::uuid IS NULL OR (occurred_at, id) < (SELECT occurred_at, id FROM identity.login_attempts WHERE id = @after::uuid))
            ORDER BY occurred_at DESC, id DESC LIMIT @take
            """, r => new LoginAttemptRow(r.GetGuid(0), r.GetDateTime(1), r.Get<string>("ip_address"), r.Get<string>("user_agent"), r.GetString(4), r.Get<string>("failure_code")),
            ("u", userId), ("after", after), ("take", size + 1));
        var page = rows.Take(size).ToList();
        return Result<LoginAttemptPage>.Success(new LoginAttemptPage(page, rows.Count > size ? page[^1].Id.ToString() : null));
    }
}
