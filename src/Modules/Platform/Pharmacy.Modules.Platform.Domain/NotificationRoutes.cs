namespace Pharmacy.Modules.Platform.Domain;

/// <param name="Key">Name of the texts in the web app: <c>notifications:{Key}.title</c> and <c>.body</c>.</param>
/// <param name="Roles">Roles that receive it.</param>
/// <param name="Permission">Needed to open the linked record; a user without it gets no notification (BR-10-008).</param>
public sealed record NotificationRoute(string Type, string Key, string Severity, string Permission, IReadOnlyList<string> Roles, IReadOnlyList<string> Parameters);

/// <summary>
/// Who receives which notification (SPEC-10 §8.2). The defaults live in code; a table of rules is added when they become
/// editable (US-10-11). Types of later releases are added together with their feature.
/// </summary>
public static class NotificationRoutes
{
    public static IReadOnlyDictionary<string, NotificationRoute> All { get; } = new NotificationRoute[]
    {
        new("LOW_STOCK", "lowStock", "Warning", "inventory.stock.read", ["MANAGER", "INVENTORY"], ["medicineName", "sellableQty", "reorderMin"]),
        new("NEAR_EXPIRY", "nearExpiry", "Warning", "inventory.stock.read", ["MANAGER", "INVENTORY", "PHARMACIST"], ["batchCount", "valuation", "businessDate"]),
        new("EXPIRED_DETECTED", "expiredDetected", "Critical", "inventory.stock.read", ["MANAGER", "INVENTORY", "PHARMACIST"], ["batchCount", "valuation", "businessDate"]),
        new("CASH_VARIANCE_ABOVE_THRESHOLD", "cashVarianceAboveThreshold", "Warning", "sales.cash-sessions.manage", ["MANAGER", "OWNER"], ["cashierName", "variance", "businessDate"]),
        new("CASH_SESSION_FORCE_CLOSED", "cashSessionForceClosed", "Warning", "sales.cash-sessions.open-close", ["CASHIER", "PHARMACIST", "MANAGER", "OWNER"], ["managerName", "businessDate"]),
        new("CASH_SESSION_STILL_OPEN", "cashSessionStillOpen", "Warning", "sales.cash-sessions.manage", ["MANAGER", "OWNER"], ["cashierName", "businessDate"]),
        new("ATTACHMENT_INFECTED", "attachmentInfected", "Critical", "prescriptions.prescriptions.read", ["CASHIER", "PHARMACIST", "MANAGER", "OWNER"], ["prescriptionNumber"]),
        new("RETURN_PENDING_APPROVAL", "returnPendingApproval", "Warning", "sales.returns.approve", ["MANAGER", "OWNER"], ["userName", "invoiceNumber", "amount"]),
        new("RETURN_REJECTED", "returnRejected", "Warning", "sales.returns.create", ["CASHIER", "PHARMACIST", "MANAGER", "OWNER"], ["invoiceNumber", "amount", "reason"]),
        new("RECONCILIATION_DRIFT_DETECTED", "reconciliationDriftDetected", "Critical", "inventory.stock.read", ["OWNER", "MANAGER"], ["batchCount", "businessDate"]),
        new("PO_PENDING_APPROVAL", "orderPendingApproval", "Warning", "procurement.purchase-orders.approve", ["MANAGER", "OWNER"], ["userName", "supplierName", "orderNumber", "amount"]),
        new("PO_APPROVED", "orderApproved", "Information", "procurement.purchase-orders.read", ["INVENTORY", "MANAGER", "OWNER"], ["orderNumber", "amount"]),
        new("PO_REJECTED", "orderRejected", "Warning", "procurement.purchase-orders.read", ["INVENTORY", "MANAGER", "OWNER"], ["orderNumber", "amount", "reason"]),
        new("PO_CANCELLED", "orderCancelled", "Warning", "procurement.purchase-orders.read", ["INVENTORY", "MANAGER", "OWNER"], ["orderNumber", "amount", "reason"]),
        new("PO_CLOSED", "orderClosed", "Information", "procurement.purchase-orders.read", ["INVENTORY", "MANAGER", "OWNER"], ["orderNumber", "amount"]),
        new("PAYABLES_DRIFT_DETECTED", "payablesDriftDetected", "Critical", "procurement.supplier-ledger.read", ["OWNER", "MANAGER", "ACCOUNTANT"], ["supplierCount", "businessDate"]),
        new("FIGURES_DRIFT_DETECTED", "figuresDriftDetected", "Critical", "reports.projections.manage", ["OWNER"], ["dayCount", "businessDate"]),
        new("AUDIT_CHAIN_INTEGRITY_FAILURE", "auditChainFailure", "Critical", "audit.chain.verify", ["OWNER"], ["sequence"]),
        new("EXPORT_READY", "exportReady", "Information", "notifications.read", ["OWNER", "MANAGER", "PHARMACIST", "CASHIER", "INVENTORY", "ACCOUNTANT"], ["exportKind", "fileName"]),
        new("EXPORT_FAILED", "exportFailed", "Warning", "notifications.read", ["OWNER", "MANAGER", "PHARMACIST", "CASHIER", "INVENTORY", "ACCOUNTANT"], ["exportKind"]),
    }.ToDictionary(r => r.Type, StringComparer.Ordinal);
}
