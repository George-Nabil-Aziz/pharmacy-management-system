using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.Modules.Inventory.Infrastructure;

/// <summary>Tells those who may approve that an adjustment, a write-off or a stocktake waits for them (US-10-10).</summary>
internal static class PendingApproval
{
    /// <param name="eventKey">One submission: a stocktake that was sent back is submitted again.</param>
    /// <param name="involved">Whoever wrote, counted or submitted it may not approve it (BR-10-011, BR-G-28).</param>
    public static NotificationRequested Notice(DbSession s, Actor actor, Guid branchId, string documentType, Guid id, string number, string eventKey, string permission, IReadOnlyCollection<Guid> involved)
        => new(s.Transaction!, actor.OrganizationId, branchId, NotificationType.AdjustmentPendingApproval,
            new Dictionary<string, object?> { ["userName"] = actor.FullName, ["documentKind"] = documentType, ["documentNumber"] = number },
            documentType, id, EventKey: eventKey, Permission: permission, ExceptUserIds: involved);
}
