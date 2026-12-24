using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Domain;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record UserFilter(string? Status, Guid? RoleId, Guid? BranchId, string? Search);

/// <summary>A field that is missing stays as it is; an empty phone number removes it.</summary>
public sealed record ProfileUpdate(string? FullName, string? PhoneNumber, string? PreferredLanguage);

/// <summary>
/// The staff directory (US-01-13). Without organization-wide scope a user sees themselves and the users who share a
/// branch with them.
/// </summary>
public sealed class UserDirectory(Db db, TimeProvider clock)
{
    private static readonly string[] Statuses = ["Invited", "Active", "Locked", "Deactivated"];

    public async Task<Result<Page<UserDetails>>> ListAsync(Actor actor, UserFilter filter, int? page, int? pageSize, CancellationToken cancellationToken)
    {
        var paging = Paging.From(page, pageSize);
        if (!paging.IsSuccess)
        {
            return Result<Page<UserDetails>>.Failure(paging.Error!);
        }

        var search = string.IsNullOrWhiteSpace(filter.Search) ? null : filter.Search.Trim().ToLowerInvariant();
        if (search?.Length is < 2 or > 100)
        {
            return Result<Page<UserDetails>>.Failure(Errors.Validation(("search", "COMMON.SEARCH_LENGTH_INVALID")));
        }

        if (filter.Status is not null && !Statuses.Contains(filter.Status))
        {
            return Result<Page<UserDetails>>.Failure(Errors.Validation(("status", "IDENTITY.STATUS_INVALID")));
        }

        const string Where = $"""
             WHERE u.organization_id = @o
               AND (@all OR u.id = @self OR EXISTS (SELECT 1 FROM identity.user_branches b WHERE b.user_id = u.id AND b.branch_id = ANY (@mine)))
               AND (@status::text IS NULL OR {UserAccess.EffectiveStatus} = @status)
               AND (@role::uuid IS NULL OR EXISTS (SELECT 1 FROM identity.user_roles ur WHERE ur.user_id = u.id AND ur.role_id = @role))
               AND (@branch::uuid IS NULL OR EXISTS (SELECT 1 FROM identity.user_branches b WHERE b.user_id = u.id AND b.branch_id = @branch))
               AND (@search::text IS NULL OR strpos(lower(u.full_name), @search) > 0 OR strpos(u.email, @search) > 0)
            """;
        (string, object?)[] parameters =
        [
            ("o", actor.OrganizationId), ("now", clock.GetUtcNow().UtcDateTime), ("all", actor.AllBranches), ("self", actor.UserId), ("mine", actor.Branches.Select(b => b.Id).ToArray()),
            ("status", filter.Status), ("role", filter.RoleId), ("branch", filter.BranchId), ("search", search),
        ];

        await using var s = await db.OpenAsync(cancellationToken);
        var roles = await RoleStore.ListAsync(s, actor.OrganizationId);
        var total = await s.ScalarAsync<long>("SELECT count(*) FROM identity.users u" + Where, parameters);
        var items = await s.QueryAsync(UserAccess.Columns + Where + " ORDER BY u.full_name, u.id LIMIT @take OFFSET @skip", r => UserAccess.Map(r, roles),
            [.. parameters, ("take", paging.Value!.Size), ("skip", paging.Value.Offset)]);
        return Result<Page<UserDetails>>.Success(new Page<UserDetails>(items, paging.Value.Number, paging.Value.Size, total));
    }

    public async Task<Result<UserDetails>> GetAsync(Actor actor, Guid userId, CancellationToken cancellationToken)
    {
        await using var s = await db.OpenAsync(cancellationToken);
        var user = await UserAccess.FindAsync(s, actor.OrganizationId, userId, clock.GetUtcNow().UtcDateTime);
        return user is null ? Result<UserDetails>.Failure(UserAccess.NotFound)
            : user.Id == actor.UserId || actor.AllBranches || user.Branches.Any(b => actor.HasBranch(b.BranchId)) ? Result<UserDetails>.Success(user)
            : Result<UserDetails>.Failure(UserAccess.OutsideScope);
    }

    public Task<Result<UserDetails>> UpdateProfileAsync(Actor actor, Guid userId, ProfileUpdate update, string? ifMatch, CancellationToken cancellationToken)
    {
        var fullName = update.FullName?.Trim();
        var phone = string.IsNullOrWhiteSpace(update.PhoneNumber) ? null : UserFields.ToE164(update.PhoneNumber.Trim());
        var errors = new List<(string, string)>();
        if (fullName is not null && !UserFields.IsFullName(fullName)) errors.Add(("fullName", "IDENTITY.FULL_NAME_INVALID"));
        if (phone is null && !string.IsNullOrWhiteSpace(update.PhoneNumber)) errors.Add(("phoneNumber", "IDENTITY.PHONE_INVALID"));
        if (update.PreferredLanguage is not null && !UserFields.IsLanguage(update.PreferredLanguage)) errors.Add(("preferredLanguage", "IDENTITY.LANGUAGE_INVALID"));
        if (errors.Count > 0)
        {
            return Task.FromResult(Result<UserDetails>.Failure(Errors.Validation([.. errors])));
        }

        return db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var found = (await UserAccess.LockManagedAsync(s, actor, userId, now, allowSelf: true)).CheckVersion(ifMatch);
            if (!found.IsSuccess)
            {
                return found;
            }

            var before = found.Value!;
            await s.ExecuteAsync("UPDATE identity.users SET full_name = @name, phone_number = @phone, preferred_language = @lang, updated_at = @now WHERE id = @u",
                ("name", fullName ?? before.FullName), ("phone", update.PhoneNumber is null ? before.PhoneNumber : phone), ("lang", update.PreferredLanguage ?? before.PreferredLanguage),
                ("now", now), ("u", userId));
            var after = (await UserAccess.FindAsync(s, actor.OrganizationId, userId, now))!;
            await s.AuditAsync(actor, "IDENTITY.USER_UPDATED", "User", userId,
                new { before.FullName, before.PhoneNumber, before.PreferredLanguage }, new { after.FullName, after.PhoneNumber, after.PreferredLanguage });
            return Result<UserDetails>.Success(after);
        }, cancellationToken);
    }
}
