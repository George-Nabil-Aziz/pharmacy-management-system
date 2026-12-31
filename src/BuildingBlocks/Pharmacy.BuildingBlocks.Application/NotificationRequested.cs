using System.Data.Common;

namespace Pharmacy.BuildingBlocks.Application;

/// <summary>The notification types of the first release (SPEC-10 §8.2). The Platform module knows who receives each type.</summary>
public static class NotificationType
{
    /// <summary>Parameters: medicineName, sellableQty, reorderMin.</summary>
    public const string LowStock = "LOW_STOCK";

    /// <summary>Parameters: batchCount, valuation, businessDate.</summary>
    public const string NearExpiry = "NEAR_EXPIRY";

    /// <summary>Parameters: batchCount, valuation, businessDate.</summary>
    public const string ExpiredDetected = "EXPIRED_DETECTED";

    /// <summary>Parameters: cashierName, variance, businessDate.</summary>
    public const string CashVarianceAboveThreshold = "CASH_VARIANCE_ABOVE_THRESHOLD";

    /// <summary>To the owner of the session only. Parameters: managerName, businessDate.</summary>
    public const string CashSessionForceClosed = "CASH_SESSION_FORCE_CLOSED";

    /// <summary>Parameters: cashierName, businessDate (when it was opened).</summary>
    public const string CashSessionStillOpen = "CASH_SESSION_STILL_OPEN";

    /// <summary>To the uploader only. Parameters: prescriptionNumber.</summary>
    public const string AttachmentInfected = "ATTACHMENT_INFECTED";

    /// <summary>Parameters: userName, invoiceNumber, amount.</summary>
    public const string ReturnPendingApproval = "RETURN_PENDING_APPROVAL";

    /// <summary>Parameters: invoiceNumber, amount, reason. Only for the creator of the return.</summary>
    public const string ReturnRejected = "RETURN_REJECTED";

    /// <summary>Parameters: batchCount, businessDate.</summary>
    public const string ReconciliationDriftDetected = "RECONCILIATION_DRIFT_DETECTED";

    /// <summary>Parameters: userName, supplierName, orderNumber, amount.</summary>
    public const string PurchaseOrderPendingApproval = "PO_PENDING_APPROVAL";

    /// <summary>To the submitter only. Parameters: orderNumber, amount.</summary>
    public const string PurchaseOrderApproved = "PO_APPROVED";

    /// <summary>To the submitter only. Parameters: orderNumber, amount, reason.</summary>
    public const string PurchaseOrderRejected = "PO_REJECTED";

    /// <summary>To the submitter, or the writer of a draft. Parameters: orderNumber, amount, reason.</summary>
    public const string PurchaseOrderCancelled = "PO_CANCELLED";

    /// <summary>To the submitter only. Parameters: orderNumber, amount.</summary>
    public const string PurchaseOrderClosed = "PO_CLOSED";

    /// <summary>A goods receipt was posted for an order. Parameters: orderNumber, receiptNumber, supplierName.</summary>
    public const string PurchaseOrderReceived = "PO_RECEIVED";

    /// <summary>An adjustment, a write-off or a stocktake waits for approval. The request names the permission of its kind. Parameters: userName, documentKind (the entity type), documentNumber.</summary>
    public const string AdjustmentPendingApproval = "ADJUSTMENT_PENDING_APPROVAL";

    /// <summary>Parameters: supplierCount, businessDate.</summary>
    public const string PayablesDriftDetected = "PAYABLES_DRIFT_DETECTED";

    /// <summary>A large expense waits. Parameters: userName, amount.</summary>
    public const string ExpensePendingApproval = "EXPENSE_PENDING_APPROVAL";

    /// <summary>To whoever recorded it only. Parameters: amount.</summary>
    public const string ExpenseApproved = "EXPENSE_APPROVED";

    /// <summary>To whoever recorded it only. Parameters: amount, reason.</summary>
    public const string ExpenseRejected = "EXPENSE_REJECTED";

    /// <summary>Parameters: dayCount, businessDate.</summary>
    public const string FiguresDriftDetected = "FIGURES_DRIFT_DETECTED";

    /// <summary>Unusual activity on a date. Parameters: findingCount, businessDate.</summary>
    public const string SuspiciousActivityDetected = "SUSPICIOUS_ACTIVITY_DETECTED";

    /// <summary>The audit log was changed outside the application, or is no longer sealed. Parameters: sequence ("-" without one).</summary>
    public const string AuditChainIntegrityFailure = "AUDIT_CHAIN_INTEGRITY_FAILURE";

    /// <summary>A job of the server failed three times in a row. Parameters: jobName, failureCount.</summary>
    public const string BackgroundJobFailing = "BACKGROUND_JOB_FAILING";

    /// <summary>To the requester only. Parameters: exportKind, fileName.</summary>
    public const string ExportReady = "EXPORT_READY";

    /// <summary>To the requester only. Parameters: exportKind.</summary>
    public const string ExportFailed = "EXPORT_FAILED";

    /// <summary>The notifications of a day in one, made by Platform itself. Parameters: itemCount, types (each with type and count).</summary>
    public const string Digest = "DIGEST";
}

/// <summary>
/// Any module publishes this to notify users; Platform, which other modules cannot reference, stores the notification for
/// the right users. It is stored in <paramref name="Transaction"/>, so it exists only if the business change is committed.
/// </summary>
/// <param name="Type">One of <see cref="NotificationType"/>.</param>
/// <param name="Parameters">Values for the translated text. Only the parameters of the type are accepted; never patient data (BR-10-009).</param>
/// <param name="EntityType">What the notification links to, for example <c>Medicine</c>.</param>
/// <param name="DedupKey">
/// A second request with the same key within 24 hours is ignored, also when both arrive at once. Examples:
/// <c>LOW_STOCK:{branch}:{medicine}</c>, <c>NEAR_EXPIRY:{branch}:{businessDate}</c>. Null: never ignored.
/// </param>
/// <param name="RecipientUserId">Of the users who may receive this type, only this one, for example the creator of a document.</param>
/// <param name="EventKey">
/// The event itself, for example the id of the posted receipt. Every further request of this type with the same key is ignored, however
/// late it comes. Unlike <paramref name="DedupKey"/> it is for something that happens once.
/// </param>
/// <param name="Permission">For a type about several kinds of documents: the permission that this one needs. Null: the permission of the type.</param>
/// <param name="ExceptUserIds">They know already, or may not decide about their own document.</param>
public sealed record NotificationRequested(
    DbTransaction Transaction,
    Guid OrganizationId,
    Guid? BranchId,
    string Type,
    IReadOnlyDictionary<string, object?> Parameters,
    string? EntityType = null,
    Guid? EntityId = null,
    string? DedupKey = null,
    Guid? RecipientUserId = null,
    string? EventKey = null,
    string? Permission = null,
    IReadOnlyCollection<Guid>? ExceptUserIds = null) : IDomainEvent;
