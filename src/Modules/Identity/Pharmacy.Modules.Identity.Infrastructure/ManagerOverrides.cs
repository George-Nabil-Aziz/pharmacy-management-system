using System.Data.Common;
using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Identity.Domain;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Identity.Infrastructure;

/// <param name="Code">Of the approver's authenticator, or a recovery code; needed only when they use two-step sign-in.</param>
public sealed record OverrideRequest(string? OverriderEmail, string? Password, string? Permission, string? ContextType, string? ContextHash, string? Reason, string? Code = null);

public sealed record OverridingUser(Guid Id, string FullName);

public sealed record OverrideGrant(Guid ManagerOverrideId, DateTime ExpiresAt, OverridingUser OverridingUser);

/// <summary>
/// A second person approves one operation at the POS with their own credentials (US-01-17). No session is created for
/// them. Every refusal looks the same to the caller; the audit log has the reason.
/// </summary>
public sealed class ManagerOverrides(Db db, ISettingsReader settings, MfaKey mfaKey, TimeProvider clock) : IManagerOverrides
{
    private static readonly Error Denied = new("IDENTITY.OVERRIDE_DENIED", "The approval was refused.", ErrorKind.Forbidden);

    private sealed record Approver(bool AllBranches, RoleAccess Access, bool InBranch);

    private sealed record Usable(Guid ApprovedBy, DateTime ExpiresAt, string? Reason, RoleAccess Access);

    public async Task<Result<OverrideGrant>> GrantAsync(Actor actor, Guid branchId, OverrideRequest request, string? ip, string? userAgent, CancellationToken cancellationToken)
    {
        var hash = request.ContextHash?.ToLowerInvariant() ?? "";
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        var errors = new List<(string, string)>();
        if (string.IsNullOrWhiteSpace(request.OverriderEmail)) errors.Add(("overriderEmail", "COMMON.REQUIRED"));
        if (string.IsNullOrEmpty(request.Password)) errors.Add(("password", "COMMON.REQUIRED"));
        if (!PermissionCatalog.All.Any(p => p.Code == request.Permission && p.IsOverrideEligible)) errors.Add(("permission", "IDENTITY.OVERRIDE_PERMISSION_NOT_ELIGIBLE"));
        if (!OverrideContexts.All.Contains(request.ContextType)) errors.Add(("contextType", "IDENTITY.OVERRIDE_CONTEXT_INVALID"));
        if (hash.Length != 64 || !hash.All(char.IsAsciiHexDigit)) errors.Add(("contextHash", "IDENTITY.OVERRIDE_CONTEXT_INVALID"));
        if (reason?.Length > 200) errors.Add(("reason", "COMMON.TOO_LONG"));
        if (errors.Count > 0)
        {
            return Result<OverrideGrant>.Failure(Errors.Validation([.. errors]));
        }

        var lifetime = TimeSpan.FromSeconds(await settings.GetAsync(PharmacySettings.ManagerOverrideTtlSeconds, actor.OrganizationId, null, cancellationToken));
        var mfaRequired = mfaKey.IsAvailable && await settings.GetAsync(PharmacySettings.RequireMfaForOwnerAndManager, actor.OrganizationId, null, cancellationToken);
        return await db.CommitAlwaysAsync(async s =>
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var source = new AttemptSource(ip, userAgent, actor.CorrelationId);
            var verified = await Credentials.VerifyAsync(s, EmailAddress.Normalize(request.OverriderEmail!), request.Password!, source, now);
            var refusal = !verified.IsSuccess ? verified.Error!.Code
                : await SecondFactorRefusalAsync(s, verified.Value!, request.Code, mfaRequired, source, now) ?? await RefusalAsync(s, actor, branchId, verified.Value!, request.Permission!);
            if (refusal is not null)
            {
                await s.AuditAsync(actor, "IDENTITY.OVERRIDE_DENIED", "User", verified.Value?.Id ?? actor.UserId, after: new { request.Permission, request.ContextType, refusal }, branchId: branchId);
                return Result<OverrideGrant>.Failure(Denied);
            }

            var approver = verified.Value!;
            var grant = new OverrideGrant(Guid.CreateVersion7(), now + lifetime, new OverridingUser(approver.Id, approver.FullName));
            await s.ExecuteAsync("""
                INSERT INTO identity.manager_overrides (id, organization_id, branch_id, permission_code, context_type, context_hash, requested_by_user_id, approved_by_user_id, reason, issued_at, expires_at)
                VALUES (@id, @o, @b, @permission, @type, @hash, @by, @approver, @reason, @now, @expires)
                """, ("id", grant.ManagerOverrideId), ("o", actor.OrganizationId), ("b", branchId), ("permission", request.Permission), ("type", request.ContextType), ("hash", hash),
                ("by", actor.UserId), ("approver", approver.Id), ("reason", reason), ("now", now), ("expires", grant.ExpiresAt));
            await s.AuditAsync(actor, "IDENTITY.OVERRIDE_GRANTED", "ManagerOverride", grant.ManagerOverrideId,
                after: new { approvedBy = approver.Id, request.Permission, request.ContextType, reason }, branchId: branchId);
            return Result<OverrideGrant>.Success(grant);
        }, cancellationToken);
    }

    public async Task<ApprovedOverride?> ConsumeAsync(DbTransaction transaction, OverrideUse use, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(use);
        var s = DbSession.Join(transaction, cancellationToken);
        var found = await s.FirstAsync($"""
            SELECT m.approved_by_user_id, m.expires_at, m.reason, {RoleAccess.Columns}
            FROM identity.manager_overrides m JOIN identity.users u ON u.id = m.approved_by_user_id
            WHERE m.id = @id AND m.organization_id = @o AND m.branch_id = @b AND m.requested_by_user_id = @by AND m.permission_code = @permission
              AND m.context_type = @type AND m.context_hash = @hash AND m.consumed_at IS NULL
            FOR UPDATE OF m
            """, r => new Usable(r.GetGuid(0), r.GetDateTime(1), r.Get<string>("reason"), RoleAccess.Read(r)),
            ("id", use.OverrideId), ("o", use.OrganizationId), ("b", use.BranchId), ("by", use.RequestedByUserId), ("permission", use.Permission),
            ("type", use.ContextType), ("hash", use.ContextHash.ToLowerInvariant()));

        // The time is read after the lock: the override may have expired while this request was waiting.
        var now = clock.GetUtcNow().UtcDateTime;
        if (found is null || found.ExpiresAt <= now || await AccessRefusalAsync(s, use.BranchId, found.ApprovedBy, use.Permission) is not null) // rights may have ended since
        {
            return null;
        }

        await s.ExecuteAsync("UPDATE identity.manager_overrides SET consumed_at = @now, consumed_by_document_type = @type, consumed_by_document_id = @doc WHERE id = @id",
            ("now", now), ("type", use.DocumentType), ("doc", use.DocumentId), ("id", use.OverrideId));
        await AuditWriter.WriteAsync(s.Connection, s.Transaction!, new AuditEntry(use.OrganizationId, use.BranchId, use.RequestedByUserId, "IDENTITY.OVERRIDE_CONSUMED", "ManagerOverride", use.OverrideId,
            null, JsonSerializer.Serialize(new { approvedBy = found.ApprovedBy, use.Permission, use.DocumentType, use.DocumentId }, JsonSerializerOptions.Web), use.CorrelationId), cancellationToken);
        return new ApprovedOverride(found.ApprovedBy, found.Access.SystemRoleCodes, found.Reason) { ApproverCustomDiscountPercent = found.Access.CustomDiscountPercent };
    }

    /// <summary>
    /// An approval is a sign-in for one operation, so it needs the second factor too, and is no way around the rule of the pharmacy
    /// (BR-01-023). A missing code is not counted as a wrong one; the answer does not tell the two apart.
    /// </summary>
    private async Task<string?> SecondFactorRefusalAsync(DbSession s, Account approver, string? code, bool required, AttemptSource source, DateTime now)
    {
        if (!await SecondFactor.IsEnabledAsync(s, approver.Id))
        {
            var access = await s.FirstAsync($"SELECT {RoleAccess.Columns} FROM identity.users u WHERE u.id = @u", RoleAccess.Read, ("u", approver.Id));
            return required && MfaPolicy.AppliesTo(access!.Roles, access.CustomPermissions) ? "IDENTITY.MFA_ENROLLMENT_REQUIRED" : null;
        }

        return string.IsNullOrWhiteSpace(code) ? "MfaCodeMissing" : (await SecondFactor.VerifyAsync(s, mfaKey, approver, code, source, now)).Error?.Code;
    }

    /// <summary>Why a person with the right password still cannot approve, or null when they can.</summary>
    private static async Task<string?> RefusalAsync(DbSession s, Actor actor, Guid branchId, Account approver, string permission)
    {
        if (approver.Id == actor.UserId)
        {
            return "SelfApproval";
        }

        if (approver.OrganizationId != actor.OrganizationId || approver.MustChangePassword)
        {
            return "NotAllowedToSignIn";
        }

        return await AccessRefusalAsync(s, branchId, approver.Id, permission);
    }

    private static async Task<string?> AccessRefusalAsync(DbSession s, Guid branchId, Guid approverId, string permission)
    {
        var approver = await s.FirstAsync($"""
            SELECT u.all_branches, {RoleAccess.Columns},
                   EXISTS (SELECT 1 FROM identity.user_branches b WHERE b.user_id = u.id AND b.branch_id = @b) AS in_branch
            FROM identity.users u WHERE u.id = @u AND u.status = 'Active'
            """, r => new Approver(r.GetBoolean(0), RoleAccess.Read(r), r.Get<bool>("in_branch")), ("u", approverId), ("b", branchId));
        return approver is null ? "NotAllowedToSignIn"
            : !approver.Access.Permissions.Contains(permission) ? "PermissionMissing"
            : !approver.AllBranches && !approver.InBranch ? "BranchMissing" : null;
    }
}
