using Npgsql;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

public sealed record NewUser(string? Email, string? FullName, string? PhoneNumber, string? PreferredLanguage, Guid[]? RoleIds, BranchAssignment[]? Branches, bool AllBranches);

/// <param name="TemporaryPassword">Shown once to the administrator; never stored in clear, e-mailed or logged.</param>
public sealed record UserWithPassword(Guid Id, string Status, string TemporaryPassword);

/// <summary>Creates users, directly (US-01-12) or for an invitation (US-01-11).</summary>
public sealed class UserCreation(Db db, IBranchDirectory branches, ISettingsReader settings, TimeProvider clock)
{
    private static readonly Error EmailExists = new("IDENTITY.EMAIL_ALREADY_EXISTS", "This e-mail already belongs to a user.", ErrorKind.Conflict);

    /// <summary>An active user who must replace the returned password at the first login.</summary>
    public async Task<Result<UserWithPassword>> CreateAsync(Actor actor, NewUser request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var ceiling = await CeilingAsync(actor, cancellationToken);
        return await db.TransactAsync(async s =>
        {
            var password = UserPasswords.GenerateTemporary(EmailAddress.Normalize(request.Email ?? ""));
            var created = await InsertAsync(s, actor, request, "Active", password, ceiling);
            return created.IsSuccess
                ? Result<UserWithPassword>.Success(new UserWithPassword(created.Value!.Id, created.Value.Status, password))
                : Result<UserWithPassword>.Failure(created.Error!);
        }, cancellationToken);
    }

    /// <summary>For <see cref="InsertAsync"/>; read before the transaction is opened.</summary>
    internal Task<DiscountCeiling> CeilingAsync(Actor actor, CancellationToken cancellationToken) => settings.DiscountCeilingAsync(actor, cancellationToken);

    /// <summary>Checks and inserts a user on the caller's transaction; without a password when they are invited.</summary>
    internal async Task<Result<Account>> InsertAsync(DbSession s, Actor actor, NewUser request, string status, string? temporaryPassword, DiscountCeiling discounts)
    {
        var email = EmailAddress.Normalize(request.Email ?? "");
        var fullName = request.FullName?.Trim();
        var phone = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : UserFields.ToE164(request.PhoneNumber.Trim());
        var language = request.PreferredLanguage ?? "ar";
        var roleIds = (request.RoleIds ?? []).Distinct().ToArray();
        var assignments = request.Branches ?? [];

        var errors = new List<(string, string)>();
        if (!UserFields.IsEmail(email)) errors.Add(("email", "IDENTITY.EMAIL_INVALID"));
        if (!UserFields.IsFullName(fullName)) errors.Add(("fullName", "IDENTITY.FULL_NAME_INVALID"));
        if (phone is null && !string.IsNullOrWhiteSpace(request.PhoneNumber)) errors.Add(("phoneNumber", "IDENTITY.PHONE_INVALID"));
        if (!UserFields.IsLanguage(language)) errors.Add(("preferredLanguage", "IDENTITY.LANGUAGE_INVALID"));
        if (roleIds.Length == 0) errors.Add(("roleIds", "IDENTITY.ROLES_REQUIRED"));
        if (errors.Count > 0)
        {
            return Result<Account>.Failure(Errors.Validation([.. errors]));
        }

        var roles = await RoleStore.LockForGrantAsync(s, actor.OrganizationId, roleIds);
        var allBranches = request.AllBranches || roles.Any(r => r.SystemCode == SystemRoles.Owner); // BR-01-010
        var refused = roles.Count != roleIds.Length ? UserAccess.RoleNotFound
            : UserAccess.CheckGrant(actor, roles, allBranches, discounts)
              ?? UserAccess.CheckBranches(actor, await branches.ListAsync(actor.OrganizationId, s.Ct), assignments, required: !allBranches);
        if (refused is not null)
        {
            return Result<Account>.Failure(refused);
        }

        var user = new Account(Guid.CreateVersion7(), actor.OrganizationId, email, fullName!, language, temporaryPassword is null ? null : UserPasswords.Hash(temporaryPassword), status, temporaryPassword is not null);
        await Credentials.ClearLockAsync(s, email); // attempts before the account existed
        try
        {
            await s.ExecuteAsync("""
                INSERT INTO identity.users (id, organization_id, email, full_name, phone_number, preferred_language, password_hash, status, must_change_password, all_branches, security_stamp, created_at, updated_at)
                VALUES (@id, @o, @email, @name, @phone, @lang, @hash, @status, @mustChange, @all, @stamp, @now, @now)
                """, ("id", user.Id), ("o", user.OrganizationId), ("email", email), ("name", fullName), ("phone", phone), ("lang", language), ("hash", user.PasswordHash),
                ("status", status), ("mustChange", user.MustChangePassword), ("all", allBranches), ("stamp", Guid.NewGuid()), ("now", clock.GetUtcNow().UtcDateTime));
        }
        catch (PostgresException ex) when (ex.ConstraintName == "uq_users_email")
        {
            return Result<Account>.Failure(EmailExists);
        }

        await UserAccess.SetRolesAsync(s, actor.OrganizationId, user.Id, roleIds);
        await UserAccess.SetBranchesAsync(s, actor.OrganizationId, user.Id, assignments);
        await s.AuditAsync(actor, "IDENTITY.USER_CREATED", "User", user.Id, after: new
        {
            method = temporaryPassword is null ? "Invitation" : "TemporaryPassword", roles = roles.Select(r => r.SystemCode ?? r.NameEn), branches = assignments, allBranches,
        });
        return Result<Account>.Success(user);
    }
}
