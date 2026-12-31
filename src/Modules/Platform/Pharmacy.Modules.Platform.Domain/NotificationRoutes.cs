namespace Pharmacy.Modules.Platform.Domain;

/// <param name="Key">Name of the texts in the web app: <c>notifications:{Key}.title</c> and <c>.body</c>.</param>
/// <param name="Roles">Roles that receive it. Empty: only the one user whom the event names, for example the creator of a document.</param>
/// <param name="Permission">Needed to open the linked record; a user without it gets no notification (BR-10-008).</param>
public sealed record NotificationRoute(string Type, string Key, string Severity, string Permission, IReadOnlyList<string> Roles, IReadOnlyList<string> Parameters)
{
    /// <summary>Other permissions that an event of this type may ask for instead, when it is about several kinds of documents.</summary>
    public IReadOnlyList<string> OtherPermissions { get; init; } = [];

    public bool IsPersonal => Roles.Count == 0;

    /// <summary>A rule can neither switch it off nor leave the owners out (BR-10-012).</summary>
    public bool IsMandatory { get; init; }

    /// <summary>False for what belongs to the whole organization: a branch cannot have a rule of its own for it.</summary>
    public bool HasBranch { get; init; } = true;

    /// <summary>False for the digest: it follows the rules of the types inside it.</summary>
    public bool IsConfigurable { get; init; } = true;

    public bool Accepts(string permission) => permission == Permission || OtherPermissions.Contains(permission);
}

/// <summary>
/// Who receives which notification (SPEC-10 §8.2), as long as the organization or a branch has no rule of its own (US-10-11).
/// Types of later releases are added together with their feature.
/// </summary>
public static class NotificationRoutes
{
    /// <summary>The notifications of a day in one (US-10-15).</summary>
    public static NotificationRoute Digest => All["DIGEST"];

    public static IReadOnlyDictionary<string, NotificationRoute> All { get; } = new NotificationRoute[]
    {
        new("LOW_STOCK", "lowStock", "Warning", "inventory.stock.read", ["MANAGER", "INVENTORY"], ["medicineName", "sellableQty", "reorderMin"]),
        new("NEAR_EXPIRY", "nearExpiry", "Warning", "inventory.stock.read", ["MANAGER", "INVENTORY", "PHARMACIST"], ["batchCount", "valuation", "businessDate"]),
        new("EXPIRED_DETECTED", "expiredDetected", "Critical", "inventory.stock.read", ["MANAGER", "INVENTORY", "PHARMACIST"], ["batchCount", "valuation", "businessDate"]),
        new("CASH_VARIANCE_ABOVE_THRESHOLD", "cashVarianceAboveThreshold", "Warning", "sales.cash-sessions.manage", ["MANAGER", "OWNER"], ["cashierName", "variance", "businessDate"]),
        new("CASH_SESSION_FORCE_CLOSED", "cashSessionForceClosed", "Warning", "sales.cash-sessions.open-close", [], ["managerName", "businessDate"]),
        new("CASH_SESSION_STILL_OPEN", "cashSessionStillOpen", "Warning", "sales.cash-sessions.manage", ["MANAGER", "OWNER"], ["cashierName", "businessDate"]),
        new("ATTACHMENT_INFECTED", "attachmentInfected", "Critical", "prescriptions.prescriptions.read", [], ["prescriptionNumber"]),
        new("RETURN_PENDING_APPROVAL", "returnPendingApproval", "Warning", "sales.returns.approve", ["MANAGER", "OWNER"], ["userName", "invoiceNumber", "amount"]),
        new("RETURN_REJECTED", "returnRejected", "Warning", "sales.returns.create", [], ["invoiceNumber", "amount", "reason"]),
        new("RECONCILIATION_DRIFT_DETECTED", "reconciliationDriftDetected", "Critical", "inventory.stock.read", ["OWNER", "MANAGER"], ["batchCount", "businessDate"]) { IsMandatory = true },
        new("PO_PENDING_APPROVAL", "orderPendingApproval", "Warning", "procurement.purchase-orders.approve", ["MANAGER", "OWNER"], ["userName", "supplierName", "orderNumber", "amount"]),
        new("PO_APPROVED", "orderApproved", "Information", "procurement.purchase-orders.read", [], ["orderNumber", "amount"]),
        new("PO_REJECTED", "orderRejected", "Warning", "procurement.purchase-orders.read", [], ["orderNumber", "amount", "reason"]),
        new("PO_CANCELLED", "orderCancelled", "Warning", "procurement.purchase-orders.read", [], ["orderNumber", "amount", "reason"]),
        new("PO_CLOSED", "orderClosed", "Information", "procurement.purchase-orders.read", [], ["orderNumber", "amount"]),
        new("PO_RECEIVED", "orderReceived", "Information", "procurement.purchase-orders.read", ["MANAGER", "ACCOUNTANT"], ["orderNumber", "receiptNumber", "supplierName"]),
        new("ADJUSTMENT_PENDING_APPROVAL", "adjustmentPendingApproval", "Warning", "inventory.adjustments.approve", ["MANAGER", "OWNER"], ["userName", "documentKind", "documentNumber"]) { OtherPermissions = ["inventory.write-offs.approve", "inventory.stocktakes.approve"] },
        new("EXPENSE_PENDING_APPROVAL", "expensePendingApproval", "Warning", "finance.expenses.approve", ["MANAGER", "OWNER", "ACCOUNTANT"], ["userName", "amount"]),
        new("EXPENSE_APPROVED", "expenseApproved", "Information", "finance.expenses.manage", [], ["amount"]),
        new("EXPENSE_REJECTED", "expenseRejected", "Warning", "finance.expenses.manage", [], ["amount", "reason"]),
        new("PAYABLES_DRIFT_DETECTED", "payablesDriftDetected", "Critical", "procurement.supplier-ledger.read", ["OWNER", "MANAGER", "ACCOUNTANT"], ["supplierCount", "businessDate"]),
        new("FIGURES_DRIFT_DETECTED", "figuresDriftDetected", "Critical", "reports.projections.manage", ["OWNER"], ["dayCount", "businessDate"]),
        new("SUSPICIOUS_ACTIVITY_DETECTED", "suspiciousActivityDetected", "Warning", "audit.reports.read", ["OWNER"], ["findingCount", "businessDate"]) { HasBranch = false },
        new("AUDIT_CHAIN_INTEGRITY_FAILURE", "auditChainFailure", "Critical", "audit.chain.verify", ["OWNER"], ["sequence"]) { IsMandatory = true, HasBranch = false },
        new("BACKGROUND_JOB_FAILING", "backgroundJobFailing", "Critical", "settings.operations.read", ["OWNER"], ["jobName", "failureCount"]) { IsMandatory = true, HasBranch = false },
        new("EXPORT_READY", "exportReady", "Information", "notifications.read", [], ["exportKind", "fileName"]) { HasBranch = false },
        new("EXPORT_FAILED", "exportFailed", "Warning", "notifications.read", [], ["exportKind"]) { HasBranch = false },
        new("DIGEST", "digest", "Information", "notifications.read", [], ["itemCount", "types"]) { HasBranch = false, IsConfigurable = false },
    }.ToDictionary(r => r.Type, StringComparer.Ordinal);
}
