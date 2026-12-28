using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <param name="MaxDiscountPercent">Discount that a holder may give without an approval; missing means 0.</param>
public sealed record RoleInput(string? NameEn, string? NameAr, string? Description, string?[]? Permissions, decimal? MaxDiscountPercent);

public sealed record RoleCloneInput(string? NameEn, string? NameAr, string? Description);

/// <summary>
/// Creating, cloning, changing and deleting custom roles (US-01-09). Whoever is not the owner can only touch roles that have nothing
/// that they do not hold themselves, before and after the change (BR-01-009).
/// </summary>
public sealed class CustomRoles(Db db, ISettingsReader settings, TimeProvider clock)
{
    private static readonly Error Immutable = new("IDENTITY.SYSTEM_ROLE_IMMUTABLE", "System roles cannot be changed or deleted.", ErrorKind.Conflict);
    private static readonly Error NameExists = new("IDENTITY.ROLE_NAME_EXISTS", "Another role has this name.", ErrorKind.Conflict);
    private static readonly Error InUse = new("IDENTITY.ROLE_IN_USE", "Users still have this role.", ErrorKind.Conflict);

    private sealed record Content(string NameEn, string NameAr, string? Description, IReadOnlySet<string> Permissions, decimal MaxDiscountPercent);

    public async Task<Result<RoleRow>> CreateAsync(Actor actor, RoleInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var checkedInput = Check(input);
        if (!checkedInput.IsSuccess)
        {
            return Result<RoleRow>.Failure(checkedInput.Error!);
        }

        var ceiling = await settings.DiscountCeilingAsync(actor, ct);
        return await SaveAsync(s => InsertAsync(s, actor, checkedInput.Value!, null, ceiling), ct);
    }

    public async Task<Result<RoleRow>> CloneAsync(Actor actor, Guid sourceId, RoleCloneInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var errors = CheckTexts(input.NameEn, input.NameAr, input.Description);
        if (errors.Count > 0)
        {
            return Result<RoleRow>.Failure(Errors.Validation([.. errors]));
        }

        var ceiling = await settings.DiscountCeilingAsync(actor, ct);
        return await SaveAsync(async s =>
        {
            var source = (await RoleStore.LockForGrantAsync(s, actor.OrganizationId, [sourceId])).SingleOrDefault();
            return source is null
                ? Result<RoleRow>.Failure(UserAccess.RoleNotFound)
                : await InsertAsync(s, actor, new Content(input.NameEn!.Trim(), input.NameAr!.Trim(), Clean(input.Description), source.Permissions, ceiling.LimitOf(source.SystemCode, source.MaxDiscountPercent)), source.Id, ceiling);
        }, ct);
    }

    public async Task<Result<RoleRow>> UpdateAsync(Actor actor, Guid id, RoleInput input, string? ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var ceiling = await settings.DiscountCeilingAsync(actor, ct);
        return await SaveAsync(async s =>
        {
            var found = await LockAsync(s, actor, id, ifMatch, ceiling);
            var content = Check(input);
            if ((found.Error ?? content.Error ?? Escalation(actor, content.Value!, ceiling)) is { } refused)
            {
                return Result<RoleRow>.Failure(refused);
            }

            var (before, role) = (found.Value!, content.Value!);
            await s.ExecuteAsync("UPDATE identity.roles SET name_en = @en, name_ar = @ar, description = @d, max_discount_percent = @max, updated_at = @now WHERE id = @id",
                ("en", role.NameEn), ("ar", role.NameAr), ("d", role.Description), ("max", role.MaxDiscountPercent), ("now", clock.GetUtcNow()), ("id", id));
            await s.ExecuteAsync("DELETE FROM identity.role_permissions WHERE role_id = @id", ("id", id));
            await InsertPermissionsAsync(s, actor.OrganizationId, id, role.Permissions);
            var after = (await RoleStore.FindAsync(s, actor.OrganizationId, id))!;
            await AuditAsync(s, actor, id, before, after);
            return Result<RoleRow>.Success(after);
        }, ct);
    }

    public async Task<Result> DeleteAsync(Actor actor, Guid id, string? ifMatch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var ceiling = await settings.DiscountCeilingAsync(actor, ct);
        return await db.TransactAsync(async s =>
        {
            var found = await LockAsync(s, actor, id, ifMatch, ceiling);
            if (!found.IsSuccess)
            {
                return Result.Failure(found.Error!);
            }

            // The row is locked, and giving a role locks it too, so nobody gets the role from here on.
            if (found.Value!.UserCount > 0)
            {
                return Result.Failure(InUse);
            }

            await s.ExecuteAsync("DELETE FROM identity.roles WHERE id = @id", ("id", id));
            await AuditAsync(s, actor, id, found.Value, null);
            return Result.Success();
        }, ct);
    }

    private async Task<Result<RoleRow>> InsertAsync(DbSession s, Actor actor, Content role, Guid? clonedFrom, DiscountCeiling ceiling)
    {
        if (Escalation(actor, role, ceiling) is { } refused)
        {
            return Result<RoleRow>.Failure(refused);
        }

        var (id, now) = (Guid.CreateVersion7(), clock.GetUtcNow());
        await s.ExecuteAsync("""
            INSERT INTO identity.roles (id, organization_id, name_en, name_ar, is_system, description, cloned_from_role_id, max_discount_percent, created_at, updated_at)
            VALUES (@id, @o, @en, @ar, false, @d, @from, @max, @now, @now)
            """, ("id", id), ("o", actor.OrganizationId), ("en", role.NameEn), ("ar", role.NameAr), ("d", role.Description), ("from", clonedFrom), ("max", role.MaxDiscountPercent), ("now", now));
        await InsertPermissionsAsync(s, actor.OrganizationId, id, role.Permissions);
        var created = (await RoleStore.FindAsync(s, actor.OrganizationId, id))!;
        await AuditAsync(s, actor, id, null, created);
        return Result<RoleRow>.Success(created);
    }

    private async Task<Result<RoleRow>> SaveAsync(Func<DbSession, Task<Result<RoleRow>>> save, CancellationToken ct)
    {
        try
        {
            return await db.TransactAsync(save, ct);
        }
        catch (PostgresException ex) when (ex.ConstraintName is "uq_roles_org_name_en" or "uq_roles_org_name_ar")
        {
            return Result<RoleRow>.Failure(NameExists);
        }
    }

    /// <summary>A custom role that the actor may change, in the version they know, locked until the end of the transaction.</summary>
    private static async Task<Result<RoleRow>> LockAsync(DbSession s, Actor actor, Guid id, string? ifMatch, DiscountCeiling ceiling)
    {
        await s.ExecuteAsync("SELECT 1 FROM identity.roles WHERE organization_id = @o AND id = @id AND NOT is_system FOR UPDATE", ("o", actor.OrganizationId), ("id", id));
        var role = await RoleStore.FindAsync(s, actor.OrganizationId, id);
        var refused = role is null ? UserAccess.RoleNotFound
            : role.IsSystem ? Immutable
            : ifMatch is null ? Errors.PreconditionRequired
            : ifMatch != role.ETag ? Errors.Concurrency
            : Escalation(actor, new Content(role.NameEn, role.NameAr, role.Description, role.Permissions, role.MaxDiscountPercent), ceiling);
        return refused is null ? Result<RoleRow>.Success(role!) : Result<RoleRow>.Failure(refused);
    }

    private static Error? Escalation(Actor actor, Content role, DiscountCeiling ceiling)
        => actor.IsOwner || (role.Permissions.IsSubsetOf(actor.Permissions) && role.MaxDiscountPercent <= ceiling.Own) ? null : UserAccess.Escalation;

    private static Result<Content> Check(RoleInput input)
    {
        var errors = CheckTexts(input.NameEn, input.NameAr, input.Description);
        var permissions = (input.Permissions ?? []).ToHashSet(StringComparer.Ordinal);
        if (permissions.Count == 0) errors.Add(("permissions", "IDENTITY.ROLE_PERMISSIONS_REQUIRED"));
        if (!permissions.All(PermissionCatalog.IsForOrganizations)) errors.Add(("permissions", "IDENTITY.UNKNOWN_PERMISSION"));
        var discount = input.MaxDiscountPercent ?? 0;
        if (discount is < 0 or > 100 || decimal.Round(discount, 2) != discount) errors.Add(("maxDiscountPercent", "IDENTITY.ROLE_DISCOUNT_INVALID"));
        return errors.Count > 0
            ? Result<Content>.Failure(Errors.Validation([.. errors]))
            : Result<Content>.Success(new Content(input.NameEn!.Trim(), input.NameAr!.Trim(), Clean(input.Description), permissions.OfType<string>().ToHashSet(StringComparer.Ordinal), discount));
    }

    private static List<(string, string)> CheckTexts(string? nameEn, string? nameAr, string? description)
    {
        var errors = new List<(string, string)>();
        if (!UserFields.IsRoleName(nameEn)) errors.Add(("nameEn", "IDENTITY.ROLE_NAME_INVALID"));
        if (!UserFields.IsRoleName(nameAr)) errors.Add(("nameAr", "IDENTITY.ROLE_NAME_INVALID"));
        if (Clean(description)?.Length > 300) errors.Add(("description", "COMMON.TOO_LONG"));
        return errors;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static Task<int> InsertPermissionsAsync(DbSession s, Guid organizationId, Guid roleId, IEnumerable<string> permissions)
        => s.ExecuteAsync("INSERT INTO identity.role_permissions (organization_id, role_id, permission_code) SELECT @o, @r, p FROM unnest(@p) p",
            ("o", organizationId), ("r", roleId), ("p", permissions.ToArray()));

    private static Task AuditAsync(DbSession s, Actor actor, Guid id, RoleRow? before, RoleRow? after)
    {
        static object? Snapshot(RoleRow? r) => r is null ? null : new { r.NameEn, r.NameAr, r.Description, r.MaxDiscountPercent, r.ClonedFromRoleId, permissions = r.Permissions.Order(StringComparer.Ordinal) };
        return s.AuditAsync(actor, "IDENTITY.ROLE_PERMISSIONS_CHANGED", "Role", id, Snapshot(before), Snapshot(after));
    }
}

/// <summary>The highest discount limit that a user may give, with a role or by appointing somebody: their own.</summary>
/// <param name="SystemRoles">The setting <c>RoleDiscountLimits</c>, which has the limits of the system roles.</param>
internal sealed record DiscountCeiling(decimal Own, IReadOnlyDictionary<string, decimal> SystemRoles)
{
    /// <param name="customLimit">Counts when it is no system role.</param>
    public decimal LimitOf(string? systemCode, decimal customLimit) => systemCode is null ? customLimit : SystemRoles.GetValueOrDefault(systemCode);
}

internal static class DiscountCeilings
{
    /// <summary>Reads on its own connection, so call it before opening a transaction.</summary>
    public static async Task<DiscountCeiling> DiscountCeilingAsync(this ISettingsReader settings, Actor actor, CancellationToken ct)
    {
        var limits = await settings.GetAsync(PharmacySettings.RoleDiscountLimits, actor.OrganizationId, null, ct);
        return new DiscountCeiling(actor.IsOwner ? 100 : actor.Roles.Select(r => limits.GetValueOrDefault(r)).Append(actor.CustomRoleDiscountPercent).Max(), limits);
    }
}
