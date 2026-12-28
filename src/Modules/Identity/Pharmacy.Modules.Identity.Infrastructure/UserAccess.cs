using System.Text.Json.Serialization;
using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

public readonly record struct BranchAssignment(Guid BranchId, bool IsDefault);

public sealed record UserRole(Guid Id, string? SystemCode, string NameEn, string NameAr)
{
    [JsonIgnore]
    public IReadOnlySet<string> Permissions { get; init; } = new HashSet<string>();

    /// <summary>Of a custom role.</summary>
    [JsonIgnore]
    public decimal MaxDiscountPercent { get; init; }
}

/// <summary>A user as administrators see them.</summary>
public sealed record UserDetails(Guid Id, string Email, string FullName, string? PhoneNumber, string PreferredLanguage, string Status, DateTime? LockedUntil,
    bool MustChangePassword, bool AllBranches, IReadOnlyList<UserRole> Roles, IReadOnlyList<BranchAssignment> Branches, DateTime CreatedAt)
{
    public bool MfaEnabled { get; init; }

    [JsonIgnore]
    public string ETag { get; init; } = "";

    [JsonIgnore]
    public bool IsOwner => Roles.Any(r => r.SystemCode == SystemRoles.Owner);

    /// <summary>What the audit log records about access rights.</summary>
    [JsonIgnore]
    public object AccessSnapshot => new { roles = Roles.Select(r => r.SystemCode ?? r.NameEn), branches = Branches, AllBranches };
}

/// <summary>Reading users, and the rules about who may manage whom (SPEC-01 BR-01-008, 009, 010, 013).</summary>
internal static class UserAccess
{
    public static readonly Error NotFound = new("IDENTITY.USER_NOT_FOUND", "The user was not found.", ErrorKind.NotFound);
    public static readonly Error OutsideScope = new("IDENTITY.USER_OUTSIDE_SCOPE", "This user is outside the branches you manage.", ErrorKind.Forbidden);
    private static readonly Error SelfModification = new("IDENTITY.SELF_MODIFICATION_FORBIDDEN", "You cannot do this to your own account.", ErrorKind.Forbidden);
    private static readonly Error BranchNotFound = new("ORG.BRANCH_NOT_FOUND", "The branch was not found.", ErrorKind.NotFound);

    public static readonly Error Escalation = new("IDENTITY.PRIVILEGE_ESCALATION", "You cannot grant more access than you have.", ErrorKind.Forbidden);
    public static readonly Error RoleNotFound = new("IDENTITY.ROLE_NOT_FOUND", "The role was not found.", ErrorKind.NotFound);
    public static readonly Error InvalidTransition = new("IDENTITY.INVALID_STATUS_TRANSITION", "This is not possible in the current status of the user.", ErrorKind.Conflict);

    // An expired lock ends by itself at the next login, so it is already shown as Active.
    public const string EffectiveStatus = "CASE WHEN u.status = 'Locked' AND u.locked_until <= @now THEN 'Active' ELSE u.status END";

    // Not xmin: a sign-in writes these two columns, and that is no conflict for the administrator who edits the user.
    // Every other column counts, among them updated_at, which a change of the roles or branches also writes.
    private const string ETag = "md5((to_jsonb(u) - 'last_login_at' - 'password_hash')::text)";

    public const string Columns = $"""
        SELECT u.id, u.email, u.full_name, u.phone_number, u.preferred_language, {EffectiveStatus} AS status, u.locked_until, u.must_change_password,
               u.all_branches, u.created_at, {ETag} AS etag,
               ARRAY(SELECT ur.role_id FROM identity.user_roles ur WHERE ur.user_id = u.id) AS role_ids,
               ARRAY(SELECT b.branch_id FROM identity.user_branches b WHERE b.user_id = u.id ORDER BY b.is_default DESC, b.branch_id) AS branch_ids,
               (SELECT b.branch_id FROM identity.user_branches b WHERE b.user_id = u.id AND b.is_default) AS default_branch,
               EXISTS (SELECT 1 FROM identity.user_mfa_factors f WHERE f.user_id = u.id AND f.confirmed_at IS NOT NULL) AS mfa_enabled
        FROM identity.users u
        """;

    public static UserDetails Map(NpgsqlDataReader r, IReadOnlyList<RoleRow> roles)
    {
        var roleIds = r.Get<Guid[]>("role_ids")!;
        var defaultBranch = r.Get<Guid?>("default_branch");
        return new UserDetails(r.Get<Guid>("id"), r.Get<string>("email")!, r.Get<string>("full_name")!, r.Get<string>("phone_number"), r.Get<string>("preferred_language")!,
            r.Get<string>("status")!, r.Get<DateTime?>("locked_until"), r.Get<bool>("must_change_password"), r.Get<bool>("all_branches"),
            [.. roles.Where(x => roleIds.Contains(x.Id)).Select(x => new UserRole(x.Id, x.SystemCode, x.NameEn, x.NameAr) { Permissions = x.Permissions, MaxDiscountPercent = x.MaxDiscountPercent })],
            [.. r.Get<Guid[]>("branch_ids")!.Select(b => new BranchAssignment(b, b == defaultBranch))], r.Get<DateTime>("created_at"))
        {
            ETag = r.ETag(),
            MfaEnabled = r.Get<bool>("mfa_enabled"),
        };
    }

    public static async Task<UserDetails?> FindAsync(DbSession s, Guid organizationId, Guid userId, DateTime now)
    {
        var roles = await RoleStore.ListAsync(s, organizationId);
        return await s.FirstAsync(Columns + " WHERE u.organization_id = @o AND u.id = @u", r => Map(r, roles), ("o", organizationId), ("u", userId), ("now", now));
    }

    /// <summary>
    /// Loads a user the actor may manage and locks the row until the end of the transaction.
    /// </summary>
    /// <param name="allowSelf">False for roles, branches, scope, status and password reset (BR-01-008).</param>
    /// <param name="clearLoginLock">Also forgets the failed logins. Done first, to keep the lock order of <see cref="Credentials"/>.</param>
    public static async Task<Result<UserDetails>> LockManagedAsync(DbSession s, Actor actor, Guid userId, DateTime now, bool allowSelf = false, bool clearLoginLock = false)
    {
        if (clearLoginLock && await s.ScalarAsync<string>("SELECT email FROM identity.users WHERE organization_id = @o AND id = @u", ("o", actor.OrganizationId), ("u", userId)) is { } email)
        {
            await Credentials.ClearLockAsync(s, email);
        }

        await s.ExecuteAsync("SELECT 1 FROM identity.users WHERE organization_id = @o AND id = @u FOR UPDATE", ("o", actor.OrganizationId), ("u", userId));
        return CheckManaged(actor, await FindAsync(s, actor.OrganizationId, userId, now), allowSelf);
    }

    /// <summary>412 when the user changed since the client read it, 428 without <c>If-Match</c>.</summary>
    public static Result<UserDetails> CheckVersion(this Result<UserDetails> user, string? ifMatch)
        => !user.IsSuccess ? user
            : ifMatch is null ? Result<UserDetails>.Failure(Errors.PreconditionRequired)
            : ifMatch == user.Value!.ETag ? user : Result<UserDetails>.Failure(Errors.Concurrency);

    public static Result<UserDetails> CheckManaged(Actor actor, UserDetails? user, bool allowSelf)
    {
        if (user is null)
        {
            return Result<UserDetails>.Failure(NotFound);
        }

        if (user.Id == actor.UserId)
        {
            return allowSelf ? Result<UserDetails>.Success(user) : Result<UserDetails>.Failure(SelfModification);
        }

        var inScope = (actor.IsOwner || !user.IsOwner) && (actor.AllBranches || (!user.AllBranches && user.Branches.All(b => actor.HasBranch(b.BranchId))));
        return inScope ? Result<UserDetails>.Success(user) : Result<UserDetails>.Failure(OutsideScope);
    }

    /// <summary>Which roles an actor may give is in <see cref="CanGive"/>; only an Owner gives all branches.</summary>
    public static Error? CheckGrant(Actor actor, IEnumerable<RoleRow> roles, bool allBranches, DiscountCeiling discounts)
        => (allBranches && !actor.IsOwner) || roles.Any(r => !CanGive(actor, r.SystemCode, r.Permissions, r.MaxDiscountPercent, discounts)) ? Escalation : null;

    /// <summary>
    /// For what would let the actor sign in as this user: only when they could give the user's roles themselves. Otherwise a custom role
    /// that may reset passwords would be as strong as the strongest account (BR-01-009).
    /// </summary>
    public static Error? CheckTakeover(Actor actor, UserDetails user, DiscountCeiling discounts)
        => user.Roles.All(r => CanGive(actor, r.SystemCode, r.Permissions, r.MaxDiscountPercent, discounts)) ? null : Escalation;

    /// <summary>
    /// The permissions (<see cref="SystemRoles.CanGrant"/>) and the discount limit: otherwise a copy of the manager role without discounts
    /// could make a real manager. Managers appoint every system role but the owner, whatever limits the settings give to them.
    /// </summary>
    private static bool CanGive(Actor actor, string? systemCode, IReadOnlySet<string> permissions, decimal customLimit, DiscountCeiling discounts)
        => SystemRoles.CanGrant(actor.Roles, actor.Permissions, systemCode, permissions)
           && (discounts.LimitOf(systemCode, customLimit) <= discounts.Own || (systemCode is not null && actor.Roles.Contains(SystemRoles.Manager)));

    /// <summary>Checks a set of assignments: known, active and in the actor's scope, with exactly one default (VR-01-014).</summary>
    public static Error? CheckBranches(Actor actor, IReadOnlyList<BranchInfo> all, IReadOnlyList<BranchAssignment> branches, bool required)
    {
        if (branches.Count == 0)
        {
            return required ? Errors.Validation(("branches", "IDENTITY.BRANCH_ASSIGNMENT_REQUIRED")) : null;
        }

        if (branches.Any(b => all.All(x => x.Id != b.BranchId)))
        {
            return BranchNotFound;
        }

        if (branches.Any(b => !all.First(x => x.Id == b.BranchId).IsActive) || branches.DistinctBy(b => b.BranchId).Count() != branches.Count)
        {
            return Errors.Validation(("branches", "IDENTITY.BRANCH_INVALID"));
        }

        if (branches.Count(b => b.IsDefault) != 1)
        {
            return Errors.Validation(("branches", "IDENTITY.DEFAULT_BRANCH_INVALID"));
        }

        return branches.All(b => actor.HasBranch(b.BranchId)) ? null : OutsideScope;
    }

    /// <summary>Replaces the role rows of a user.</summary>
    public static async Task SetRolesAsync(DbSession s, Guid organizationId, Guid userId, Guid[] roleIds)
    {
        await s.ExecuteAsync("DELETE FROM identity.user_roles WHERE user_id = @u", ("u", userId));
        await s.ExecuteAsync("INSERT INTO identity.user_roles (organization_id, user_id, role_id) SELECT @o, @u, r FROM unnest(@roles) r",
            ("o", organizationId), ("u", userId), ("roles", roleIds));
    }

    /// <summary>Replaces the branch rows of a user.</summary>
    public static async Task SetBranchesAsync(DbSession s, Guid organizationId, Guid userId, IReadOnlyList<BranchAssignment> branches)
    {
        await s.ExecuteAsync("DELETE FROM identity.user_branches WHERE user_id = @u", ("u", userId));
        await s.ExecuteAsync("INSERT INTO identity.user_branches (organization_id, user_id, branch_id, is_default) SELECT @o, @u, b, b = @default FROM unnest(@branches) b",
            ("o", organizationId), ("u", userId), ("branches", branches.Select(b => b.BranchId).ToArray()), ("default", branches.FirstOrDefault(b => b.IsDefault).BranchId));
    }
}
