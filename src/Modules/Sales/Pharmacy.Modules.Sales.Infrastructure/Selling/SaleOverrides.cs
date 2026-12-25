using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>What the POS sends to <c>POST /branches/{branchId}/auth/override</c> so that a manager can approve an operation on a sale.</summary>
public sealed record SaleOverrideRequest(string Permission, string ContextType, string ContextHash)
{
    private const string ReturnApprove = "sales.returns.approve";

    internal static SaleOverrideRequest Void(Guid saleId)
        => new("sales.sales.void", OverrideContexts.SaleVoid, SaleOverrideContext.Hash(SaleOverrideContext.VoidText(saleId)));

    internal static SaleOverrideRequest Return(string context) => new(ReturnApprove, OverrideContexts.ReturnApproval, SaleOverrideContext.Hash(context));

    internal static SaleOverrideRequest RefundMethod(Guid saleId, IReadOnlyList<Refund> refunds)
        => new(ReturnApprove, OverrideContexts.RefundMethod, SaleOverrideContext.Hash(SaleOverrideContext.RefundText(saleId, refunds)));

    /// <summary>By somebody who may acknowledge allergy alerts: exactly these alerts of this patient, for these reasons.</summary>
    internal static SaleOverrideRequest Allergies(Guid patientId, IEnumerable<AllergyAcknowledgement> acknowledgements)
        => new("patients.allergy-alerts.acknowledge", OverrideContexts.AllergyAcknowledgement, SaleOverrideContext.Hash(SaleOverrideContext.AllergyText(
            patientId, acknowledgements.Select(a => (a.MedicineId, a.AllergyId, a.ReasonCode ?? "", Text.Clean(a.ReasonText))))));

    /// <summary>The refusal that tells the POS which approval would help.</summary>
    internal Error AddTo(Error error) => error with { Extensions = new Dictionary<string, object?> { ["requiredOverride"] = this } };

    /// <summary>Uses the approval up for a document, in its transaction. Fails when it does not fit; the caller then rolls back.</summary>
    internal async Task<Result<ApprovedOverride>> ConsumeAsync(IManagerOverrides overrides, DbSession s, Actor actor, Guid branchId, Guid overrideId, string documentType, Guid documentId)
        => await overrides.ConsumeAsync(s.Transaction!, new OverrideUse(
            overrideId, actor.OrganizationId, branchId, actor.UserId, Permission, ContextType, ContextHash, documentType, documentId, actor.CorrelationId), s.Ct) is { } approved
            ? Result<ApprovedOverride>.Success(approved)
            : Result<ApprovedOverride>.Failure(AddTo(SalesErrors.ApprovalInvalid));
}
