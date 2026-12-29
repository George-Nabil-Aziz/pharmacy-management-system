using System.Data.Common;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

/// <param name="RecipientRoles">Codes of system roles and ids of custom roles.</param>
/// <param name="DeliveryMode"><c>Immediate</c> (default) or <c>DailyDigest</c>. A mandatory type is always told at once.</param>
/// <param name="Channels"><c>InApp</c> always, and <c>Email</c> when it is also sent by e-mail (US-10-15).</param>
public sealed record NotificationRuleInput(bool? Enabled, IReadOnlyList<string>? RecipientRoles, IReadOnlyList<Guid>? RecipientUserIds, string? DeliveryMode = null, IReadOnlyList<string>? Channels = null);

internal static class DeliveryModes
{
    public const string Immediate = "Immediate";
    public const string Digest = "DailyDigest";
}

/// <summary>A stored rule.</summary>
internal sealed record NotificationRule(Guid Id, Guid? BranchId, string Type, bool Enabled, string[] Roles, Guid[] UserIds, string DeliveryMode, bool ByEmail, string ETag)
{
    public static NotificationRule Map(Npgsql.NpgsqlDataReader r) => new(
        r.Get<Guid>("id"), r.Get<Guid?>("branch_id"), r.Get<string>("type")!, r.Get<bool>("enabled"), r.Get<string[]>("recipient_roles")!, r.Get<Guid[]>("recipient_user_ids")!, r.Get<string>("delivery_mode")!, r.Get<bool>("by_email"), r.ETag());
}

/// <param name="Source">Where the rule comes from: <c>Default</c> (the program), <c>Organization</c> or <c>Branch</c>.</param>
/// <param name="Mandatory">Cannot be switched off, and always reaches the owners.</param>
/// <param name="Personal">Goes to one user, for example the creator of a document. It can only be switched on and off.</param>
/// <param name="PossibleRoles">Roles whose users may receive this type; all others lack its permission.</param>
/// <param name="Etag">Of the rule of this level; null when there is none yet.</param>
public sealed record NotificationRuleView(
    string Type, string Severity, string Source, bool Mandatory, bool Personal, bool Enabled, IReadOnlyList<string> RecipientRoles, IReadOnlyList<Guid> RecipientUserIds, string DeliveryMode,
    IReadOnlyList<string> Channels, IReadOnlyList<string> PossibleRoles, IReadOnlyList<Guid> PossibleUserIds, string? Etag);

public sealed record RuleRole(string Value, string NameEn, string NameAr);

public sealed record RuleUser(Guid Id, string Name);

/// <summary>The rules of the organization or of one branch, with the names of everybody they can mention.</summary>
public sealed record NotificationRuleList(IReadOnlyList<NotificationRuleView> Items, IReadOnlyList<RuleRole> Roles, IReadOnlyList<RuleUser> Users);

/// <summary>
/// Rules about who receives a type of notification (US-10-11): that of the branch, or else that of the organization, or else the
/// default of the program. A rule chooses among those who may receive the type; it never gives a permission (BR-10-008).
/// </summary>
public sealed class NotificationRules(Db db, IUserDirectory users, TimeProvider clock)
{
    internal const string ReadPermission = "notifications.read";
    private const string Owner = "OWNER";
    private const string InApp = "InApp";
    private const string Email = "Email";
    private const string Columns = "SELECT id, branch_id, type, enabled, recipient_roles, recipient_user_ids, delivery_mode, by_email, xmin::text AS etag FROM platform.notification_rules WHERE organization_id = @o";

    private static readonly string[] InAppOnly = [InApp];
    private static readonly string[] AllChannels = [InApp, Email];

    internal static readonly Error UnknownType = new("NOTIFICATIONS.UNKNOWN_TYPE", "There is no such type of notification.", ErrorKind.Validation);
    private static readonly Error Mandatory = new("NOTIFICATIONS.MANDATORY_TYPE", "This notification cannot be switched off, and the owners always receive it.", ErrorKind.Unprocessable);
    private static readonly Error OrganizationOnly = new("IDENTITY.PERMISSION_DENIED", "Only users of all branches may see and change the rules of the whole organization.", ErrorKind.Forbidden);

    /// <summary>Everybody whom a rule can mention, and what they may receive.</summary>
    private sealed record Candidates(IReadOnlyList<RoleInfo> Roles, IReadOnlyList<UserInfo> Users)
    {
        public IReadOnlyList<string> RolesFor(NotificationRoute route) => [.. Roles.Where(r => r.Permissions.Any(route.Accepts)).Select(NameOf)];

        public IReadOnlyList<Guid> UsersFor(NotificationRoute route) => [.. Users.Where(u => u.Permissions.Any(route.Accepts)).Select(u => u.Id)];

        /// <summary>As without a rule: the roles of the program, and custom roles with the permission (US-01-09).</summary>
        public IReadOnlyList<string> DefaultFor(NotificationRoute route)
            => route.IsPersonal ? [] : [.. Roles.Where(r => r.SystemCode is null ? r.Permissions.Any(route.Accepts) : route.Roles.Contains(r.SystemCode)).Select(NameOf)];
    }

    private static string NameOf(RoleInfo role) => role.SystemCode ?? role.Id.ToString();

    /// <summary>The stored rule for an event, or null for the default. Personal and mandatory types keep what a rule cannot change.</summary>
    internal static async Task<NotificationRule?> EffectiveAsync(DbSession s, Guid organizationId, Guid? branchId, NotificationRoute route)
    {
        var rule = await s.FirstAsync(Columns + " AND type = @t AND (branch_id IS NULL OR branch_id = @b) ORDER BY branch_id NULLS LAST LIMIT 1", NotificationRule.Map, ("o", organizationId), ("t", route.Type), ("b", branchId));
        return rule is { Enabled: false } && route.IsMandatory ? null : rule;
    }

    /// <summary>Whether the rule, or the default, chooses this user. The caller checks permissions and branch.</summary>
    internal static bool IsRecipient(NotificationRoute route, NotificationRule? rule, UserInfo user, string permission)
        => (route.IsMandatory && user.Roles.Contains(Owner))
            || (rule is null
                ? user.Roles.Overlaps(route.Roles) || user.CustomRolePermissions.Contains(permission) // a custom role has no place in the lists of the program
                : user.Roles.Overlaps(rule.Roles) || user.CustomRoleIds.Any(id => rule.Roles.Contains(id.ToString())) || rule.UserIds.Contains(user.Id));

    /// <param name="branchId">Null: the rules of the whole organization.</param>
    public async Task<Result<NotificationRuleList>> ListAsync(Actor actor, Guid? branchId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (branchId is null && !actor.AllBranches)
        {
            return Result<NotificationRuleList>.Failure(OrganizationOnly);
        }

        var candidates = await CandidatesAsync(actor, branchId, null, cancellationToken); // on its own connection, so before the next one is opened
        await using var s = await db.OpenAsync(cancellationToken);
        var stored = await s.QueryAsync(Columns + " AND (branch_id IS NULL OR branch_id = @b)", NotificationRule.Map, ("o", actor.OrganizationId), ("b", branchId));
        return Result<NotificationRuleList>.Success(new NotificationRuleList(
            [.. Routes(branchId).Select(route => View(route, branchId, stored, candidates))],
            [.. candidates.Roles.Select(r => new RuleRole(NameOf(r), r.NameEn, r.NameAr))],
            [.. candidates.Users.Select(u => new RuleUser(u.Id, u.FullName))]));
    }

    /// <summary>Creates or changes the rule of this level. It counts for later notifications only (BR-10-013).</summary>
    /// <param name="ifMatch">The version that the user saw; null when this level had no rule.</param>
    public async Task<Result<NotificationRuleView>> SaveAsync(Actor actor, Guid? branchId, string type, NotificationRuleInput input, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        if (branchId is null && !actor.AllBranches)
        {
            return Result<NotificationRuleView>.Failure(OrganizationOnly);
        }

        if (Routes(branchId).FirstOrDefault(r => r.Type == type) is not { } route)
        {
            return Result<NotificationRuleView>.Failure(UnknownType);
        }

        return await db.TransactAsync(async s =>
        {
            var candidates = await CandidatesAsync(actor, branchId, s.Transaction, s.Ct);
            var levels = await s.QueryAsync(Columns + " AND type = @t AND (branch_id IS NULL OR branch_id = @b) FOR UPDATE", NotificationRule.Map, ("o", actor.OrganizationId), ("t", type), ("b", branchId));
            var present = levels.Find(r => r.BranchId == branchId);
            var (roles, userIds) = ((input.RecipientRoles ?? []).Distinct().ToArray(), (input.RecipientUserIds ?? []).Distinct().ToArray());
            var refused = present is not null && ifMatch is null ? Errors.PreconditionRequired
                : present?.ETag != ifMatch ? Errors.Concurrency
                : Check(route, input, roles, userIds, candidates);
            if (refused is not null)
            {
                return Result<NotificationRuleView>.Failure(refused);
            }

            var before = View(route, branchId, levels, candidates);
            var id = present?.Id ?? Guid.CreateVersion7();
            (string, object?)[] parameters = [("id", id), ("o", actor.OrganizationId), ("b", branchId), ("t", type), ("enabled", input.Enabled), ("roles", roles), ("users", userIds),
                ("mode", input.DeliveryMode ?? DeliveryModes.Immediate), ("email", input.Channels?.Contains(Email) == true), ("now", clock.GetUtcNow()), ("u", actor.UserId)];
            var written = await s.ExecuteAsync(present is null
                ? """
                  INSERT INTO platform.notification_rules (id, organization_id, branch_id, type, enabled, recipient_roles, recipient_user_ids, delivery_mode, by_email, updated_at, updated_by)
                  VALUES (@id, @o, @b, @t, @enabled, @roles, @users, @mode, @email, @now, @u) ON CONFLICT ON CONSTRAINT uq_notification_rules_type DO NOTHING
                  """
                : "UPDATE platform.notification_rules SET enabled = @enabled, recipient_roles = @roles, recipient_user_ids = @users, delivery_mode = @mode, by_email = @email, updated_at = @now, updated_by = @u WHERE organization_id = @o AND id = @id", parameters);
            if (written == 0)
            {
                return Result<NotificationRuleView>.Failure(Errors.Concurrency); // somebody else created it in the meantime
            }

            var after = View(route, branchId, await s.QueryAsync(Columns + " AND id = @id", NotificationRule.Map, ("o", actor.OrganizationId), ("id", id)), candidates);
            await AuditAsync(s, actor, id, branchId, before, after);
            return Result<NotificationRuleView>.Success(after);
        }, cancellationToken);
    }

    /// <summary>Removes the rule of a branch, which then follows the organization again. Repeating it changes nothing.</summary>
    public Task<Result> RemoveAsync(Actor actor, Guid branchId, string type, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return Routes(branchId).FirstOrDefault(r => r.Type == type) is not { } route
            ? Task.FromResult(Result.Failure(UnknownType))
            : db.TransactAsync(async s =>
            {
                var candidates = await CandidatesAsync(actor, branchId, s.Transaction, s.Ct);
                var levels = await s.QueryAsync(Columns + " AND type = @t AND (branch_id IS NULL OR branch_id = @b) FOR UPDATE", NotificationRule.Map, ("o", actor.OrganizationId), ("t", type), ("b", branchId));
                if (levels.Find(r => r.BranchId == branchId) is { } present)
                {
                    await s.ExecuteAsync("DELETE FROM platform.notification_rules WHERE organization_id = @o AND id = @id", ("o", actor.OrganizationId), ("id", present.Id));
                    await AuditAsync(s, actor, present.Id, branchId, View(route, branchId, levels, candidates), View(route, branchId, levels.FindAll(r => r.BranchId is null), candidates));
                }

                return Result.Success();
            }, cancellationToken);
    }

    /// <summary>The types that this level can have a rule for.</summary>
    private static IEnumerable<NotificationRoute> Routes(Guid? branchId) => NotificationRoutes.All.Values.Where(r => r.IsConfigurable && (branchId is null || r.HasBranch));

    /// <summary>A branch only offers its own users.</summary>
    private async Task<Candidates> CandidatesAsync(Actor actor, Guid? branchId, DbTransaction? transaction, CancellationToken ct)
    {
        var everybody = await users.ListAsync(actor.OrganizationId, transaction, ct);
        var roles = await users.ListRolesAsync(actor.OrganizationId, transaction, ct);
        return new Candidates(roles, [.. everybody.Where(u => u.IsActive && u.Permissions.Contains(ReadPermission) && (branchId is null || u.HasBranch(branchId.Value)))]);
    }

    private static NotificationRuleView View(NotificationRoute route, Guid? branchId, List<NotificationRule> stored, Candidates candidates)
    {
        var own = stored.Find(r => r.Type == route.Type && r.BranchId == branchId);
        var rule = own ?? stored.Find(r => r.Type == route.Type && r.BranchId is null);
        var (possibleRoles, possibleUsers) = route.IsPersonal ? ([], []) : (candidates.RolesFor(route), candidates.UsersFor(route));
        // Roles and users who were deleted, or lost the permission or the branch since, receive nothing and are not shown.
        return new NotificationRuleView(route.Type, route.Severity, rule is null ? "Default" : rule.BranchId is null ? "Organization" : "Branch", route.IsMandatory, route.IsPersonal, rule?.Enabled ?? true,
            rule is null ? candidates.DefaultFor(route) : [.. possibleRoles.Where(rule.Roles.Contains)], rule is null ? [] : [.. possibleUsers.Where(rule.UserIds.Contains)],
            rule?.DeliveryMode ?? DeliveryModes.Immediate, rule is { ByEmail: true } ? AllChannels : InAppOnly, possibleRoles, possibleUsers, own?.ETag);
    }

    private static Error? Check(NotificationRoute route, NotificationRuleInput input, string[] roles, Guid[] userIds, Candidates candidates)
    {
        var errors = new List<(string, string)>();
        if (input.Enabled is null) errors.Add(("enabled", "COMMON.REQUIRED"));
        if (input.DeliveryMode is not (null or DeliveryModes.Immediate or DeliveryModes.Digest) || (input.DeliveryMode == DeliveryModes.Digest && route.IsMandatory)) errors.Add(("deliveryMode", "COMMON.VALUE_INVALID"));
        if (input.Channels is { } channels && (!channels.Contains(InApp) || channels.Except(AllChannels).Any())) errors.Add(("channels", "COMMON.VALUE_INVALID"));
        if (!route.IsPersonal && input.Enabled == true && roles.Length + userIds.Length == 0) errors.Add(("recipientRoles", "COMMON.REQUIRED"));
        if (errors.Count > 0)
        {
            return Errors.Validation([.. errors]);
        }

        var (possibleRoles, possibleUsers) = route.IsPersonal ? ([], []) : (candidates.RolesFor(route), candidates.UsersFor(route));
        var wrong = new Dictionary<string, string[]>();
        if (roles.Except(possibleRoles).Any()) wrong["recipientRoles"] = [InvalidRecipient];
        if (userIds.Except(possibleUsers).Any()) wrong["recipientUserIds"] = [InvalidRecipient];
        return wrong.Count > 0 ? new Error(InvalidRecipient, "A role or a user cannot receive this notification.", ErrorKind.Unprocessable, wrong)
            : route.IsMandatory && (input.Enabled == false || !roles.Contains(Owner)) ? Mandatory : null;
    }

    private const string InvalidRecipient = "NOTIFICATIONS.INVALID_RECIPIENT";

    /// <summary>The type is the name of the changed field, so an entry says which notification it is about.</summary>
    private static Task AuditAsync(DbSession s, Actor actor, Guid id, Guid? branchId, NotificationRuleView before, NotificationRuleView after)
    {
        static object Fields(NotificationRuleView v) => new Dictionary<string, object> { [v.Type] = new { v.Source, v.Enabled, v.RecipientRoles, v.RecipientUserIds, v.DeliveryMode, v.Channels } };
        return s.AuditAsync(actor, "NOTIFICATIONS.RULE_CHANGED", "NotificationRule", id, Fields(before), Fields(after), branchId);
    }
}
