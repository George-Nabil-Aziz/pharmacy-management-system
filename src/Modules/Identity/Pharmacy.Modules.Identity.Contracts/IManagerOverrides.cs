using System.Data.Common;

namespace Pharmacy.Modules.Identity.Contracts;

/// <summary>What a manager can approve with their own credentials at the POS (list owned by SPEC-06).</summary>
public static class OverrideContexts
{
    public const string DiscountAboveLimit = "DiscountAboveLimit";
    public const string SaleVoid = "SaleVoid";
    public const string ReturnApproval = "ReturnApproval";
    public const string RefundMethod = "RefundMethod";

    /// <summary>Allergy alerts of a sale, by somebody who may acknowledge them (BR-07-011).</summary>
    public const string AllergyAcknowledgement = "AllergyAcknowledgement";

    public static IReadOnlyList<string> All { get; } = [DiscountAboveLimit, SaleVoid, ReturnApproval, RefundMethod, AllergyAcknowledgement];
}

/// <summary>The operation that uses an override. Everything must match what the manager approved.</summary>
/// <param name="ContextHash">The same SHA-256 (64 hexadecimal characters) the POS sent when it asked for the override.</param>
/// <param name="DocumentType">The document that uses it, for example <c>Sale</c>; stored with the override.</param>
public sealed record OverrideUse(
    Guid OverrideId,
    Guid OrganizationId,
    Guid BranchId,
    Guid RequestedByUserId,
    string Permission,
    string ContextType,
    string ContextHash,
    string DocumentType,
    Guid DocumentId,
    string CorrelationId);

/// <param name="ApproverRoles">System role codes of the approver, for limits that depend on the role (<c>RoleDiscountLimits</c>).</param>
public sealed record ApprovedOverride(Guid ApprovedByUserId, IReadOnlyList<string> ApproverRoles, string? Reason)
{
    /// <summary>The highest discount limit of the custom roles of the approver.</summary>
    public decimal ApproverCustomDiscountPercent { get; init; }
}

/// <summary>Manager overrides (US-01-17, BR-G-32). They are granted by <c>POST /branches/{branchId}/auth/override</c>.</summary>
public interface IManagerOverrides
{
    /// <summary>
    /// Uses the override up inside the caller's transaction: it stays unused when the caller rolls back, and of two
    /// simultaneous uses only one gets it. Returns null when it is unknown, expired, already used or approved for
    /// something else; the caller then fails with its documented error (<c>IDENTITY.OVERRIDE_GRANT_INVALID</c> in SPEC-01).
    /// </summary>
    Task<ApprovedOverride?> ConsumeAsync(DbTransaction transaction, OverrideUse use, CancellationToken cancellationToken);
}
