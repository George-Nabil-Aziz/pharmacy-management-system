using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <summary>
/// Roles, branches and organization-wide scope of a user (US-01-14, US-02-09). Every request reads them from the
/// database, so a change applies to the user's next request without signing in again.
/// </summary>
public sealed class UserAssignments(Db db, IBranchDirectory branches, ISettingsReader settings, TimeProvider clock)
{
    private static readonly Error OwnerScopeFixed = new("ORG.OWNER_SCOPE_FIXED", "An owner always has access to all branches.", ErrorKind.Unprocessable);

    public async Task<Result<UserDetails>> ReplaceRolesAsync(Actor actor, Guid userId, Guid[]? roleIds, string? ifMatch, CancellationToken cancellationToken)
    {
        var ids = (roleIds ?? []).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return Result<UserDetails>.Failure(Errors.Validation(("roleIds", "IDENTITY.ROLES_REQUIRED")));
        }

        var ceiling = await settings.DiscountCeilingAsync(actor, cancellationToken);
        return await db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            await Owners.LockAsync(s, actor.OrganizationId);
            var found = (await UserAccess.LockManagedAsync(s, actor, userId, now)).CheckVersion(ifMatch);
            if (!found.IsSuccess)
            {
                return found;
            }

            var user = found.Value!;
            var roles = await RoleStore.LockForGrantAsync(s, actor.OrganizationId, ids);
            var added = roles.Where(r => user.Roles.All(x => x.Id != r.Id));
            var refused = roles.Count != ids.Length ? UserAccess.RoleNotFound : UserAccess.CheckGrant(actor, added, allBranches: false, ceiling);
            if (refused is not null)
            {
                return Result<UserDetails>.Failure(refused);
            }

            var becomesOwner = roles.Any(r => r.SystemCode == SystemRoles.Owner);
            if (user.IsOwner && !becomesOwner && !await Owners.AnotherIsActiveAsync(s, actor.OrganizationId, userId, now))
            {
                return Result<UserDetails>.Failure(Owners.LastOwner);
            }

            await UserAccess.SetRolesAsync(s, actor.OrganizationId, userId, ids);
            return await SaveAsync(s, actor, user, user.AllBranches || becomesOwner, "IDENTITY.USER_ROLES_CHANGED", now); // BR-01-010
        }, cancellationToken);
    }

    /// <summary>For a user with organization-wide scope the branches only matter for the default one, and when the scope is taken away.</summary>
    public Task<Result<UserDetails>> ReplaceBranchesAsync(Actor actor, Guid userId, BranchAssignment[]? assignments, string? ifMatch, CancellationToken cancellationToken)
        => db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var found = (await UserAccess.LockManagedAsync(s, actor, userId, now)).CheckVersion(ifMatch);
            if (!found.IsSuccess)
            {
                return found;
            }

            var user = found.Value!;
            var refused = UserAccess.CheckBranches(actor, await branches.ListAsync(actor.OrganizationId, s.Ct), assignments ?? [], required: !user.AllBranches);
            if (refused is not null)
            {
                return Result<UserDetails>.Failure(refused);
            }

            await UserAccess.SetBranchesAsync(s, actor.OrganizationId, userId, assignments ?? []);
            return await SaveAsync(s, actor, user, user.AllBranches, "ORG.BRANCH_ASSIGNMENT_CHANGED", now);
        }, cancellationToken);

    /// <summary>Gives access to all branches, or limits the user to the assigned ones. Only an Owner may do it.</summary>
    public Task<Result<UserDetails>> SetScopeAsync(Actor actor, Guid userId, bool? allBranches, string? ifMatch, CancellationToken cancellationToken)
    {
        if (!actor.IsOwner)
        {
            return Task.FromResult(Result<UserDetails>.Failure(UserAccess.Escalation));
        }

        if (allBranches is null)
        {
            return Task.FromResult(Result<UserDetails>.Failure(Errors.Validation(("allBranches", "COMMON.REQUIRED"))));
        }

        return db.TransactAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var found = (await UserAccess.LockManagedAsync(s, actor, userId, now)).CheckVersion(ifMatch);
            if (!found.IsSuccess)
            {
                return found;
            }

            var user = found.Value!;
            if (!allBranches.Value)
            {
                if (user.IsOwner)
                {
                    return Result<UserDetails>.Failure(OwnerScopeFixed);
                }

                var active = (await branches.ListAsync(actor.OrganizationId, s.Ct)).Where(b => b.IsActive).Select(b => b.Id);
                if (!user.Branches.Select(b => b.BranchId).Intersect(active).Any())
                {
                    return Result<UserDetails>.Failure(Errors.Validation(("branches", "IDENTITY.BRANCH_ASSIGNMENT_REQUIRED")));
                }
            }

            return await SaveAsync(s, actor, user, allBranches.Value, "ORG.BRANCH_ASSIGNMENT_CHANGED", now);
        }, cancellationToken);
    }

    /// <summary>Updates the user row, which also gives it a new ETag, and records the access rights before and after.</summary>
    private static async Task<Result<UserDetails>> SaveAsync(DbSession s, Actor actor, UserDetails before, bool allBranches, string auditCode, DateTime now)
    {
        await s.ExecuteAsync("UPDATE identity.users SET all_branches = @all, updated_at = @now WHERE id = @u", ("all", allBranches), ("now", now), ("u", before.Id));
        var after = (await UserAccess.FindAsync(s, actor.OrganizationId, before.Id, now))!;
        await s.AuditAsync(actor, auditCode, "User", before.Id, before.AccessSnapshot, after.AccessSnapshot);
        return Result<UserDetails>.Success(after);
    }
}
