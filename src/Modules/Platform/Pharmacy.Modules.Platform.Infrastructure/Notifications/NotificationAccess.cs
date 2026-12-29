using Pharmacy.BuildingBlocks.Application;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Platform.Domain;

namespace Pharmacy.Modules.Platform.Infrastructure.Notifications;

/// <summary>
/// What a user may still see of their notifications: only what they could receive today. Whoever lost a role or a branch no longer finds the
/// notifications of that time, some of which have amounts and stock values (R-6). With the right back, they are there again.
/// </summary>
internal sealed record NotificationAccess(bool AllBranches, IReadOnlyCollection<Guid> Branches, IReadOnlySet<string> Permissions)
{
    /// <summary>For a query in which <c>n</c> is the notification, with <see cref="Parameters"/>.</summary>
    public const string Visible = "(n.branch_id IS NULL OR @seesAll OR n.branch_id = ANY(@seesBranches)) AND n.type = ANY(@seesTypes) AND (n.permission IS NULL OR n.permission = ANY(@seesPermissions))";

    /// <summary>For a query in which <c>r</c> is the recipient: not part of a digest, and not waiting for one (US-10-15).</summary>
    public const string OnItsOwn = "NOT r.waits_for_digest AND r.digest_id IS NULL";

    /// <summary>The same rule as <see cref="Visible"/>, for one notification.</summary>
    public bool Sees(Guid? branchId, string type, string? permission)
        => (branchId is null || AllBranches || Branches.Contains(branchId.Value)) && Permissions.Contains(NotificationRules.ReadPermission)
            && Permissions.Any(NotificationRoutes.All[type].Accepts) && (permission is null || Permissions.Contains(permission));

    public static NotificationAccess Of(Actor actor) => new(actor.AllBranches, [.. actor.Branches.Select(b => b.Id)], actor.Permissions);

    public static NotificationAccess Of(UserInfo user) => new(user.AllBranches, [.. user.BranchIds], user.Permissions);

    public (string Name, object? Value)[] Parameters(params (string Name, object? Value)[] more) =>
    [
        ("seesAll", AllBranches), ("seesBranches", Branches.ToArray()), ("seesTypes", NotificationRoutes.All.Values.Where(r => Permissions.Any(r.Accepts)).Select(r => r.Type).ToArray()), ("seesPermissions", Permissions.ToArray()),
        .. more,
    ];
}
