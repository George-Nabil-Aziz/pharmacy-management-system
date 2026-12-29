using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Identity.Contracts;
using Pharmacy.Modules.Inventory.Contracts;
using Pharmacy.Modules.Organization.Contracts;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Contracts;
using Pharmacy.Modules.Sales.Domain;
using Pharmacy.Modules.Sales.Infrastructure.CashSessions;
using Pharmacy.Modules.Sales.Infrastructure.Pricing;

namespace Pharmacy.Modules.Sales.Infrastructure.Selling;

/// <summary>The cart as it was quoted, with the payments.</summary>
/// <param name="DiscountReason">Needed for a discount above the user's limit, unless the manager gave a reason with the approval (FR-06-015).</param>
/// <param name="Payments">Empty when the total is 0.</param>
/// <param name="AllergyAcknowledgements">One for each medicine and allergy that <c>allergy-checks</c> answered with (US-07-07).</param>
/// <param name="AllergyOverrideId">The approval of somebody who may acknowledge, for a user who may not.</param>
/// <param name="ExpectedTotal">The total the customer was told. The sale is refused when the server calculates another one.</param>
public sealed record CompleteSaleInput(
    Guid? CashSessionId, IReadOnlyList<CartLineInput?>? Lines, DiscountInput? InvoiceDiscount, Guid? CartId, Guid? OverrideId, decimal? ApprovedDiscountPercent, string? DiscountReason,
    IReadOnlyList<Payment?>? Payments, decimal? ExpectedTotal,
    Guid? PatientId = null, IReadOnlyList<AllergyAcknowledgement?>? AllergyAcknowledgements = null, Guid? AllergyOverrideId = null);

/// <summary>What a sale needs and reads on other connections, so before its transaction.</summary>
internal sealed record SaleSettings(bool PricesIncludeTax, bool EnforcePrescription, IReadOnlyDictionary<string, decimal> DiscountLimits, SellerProfile Seller, string AllergyAlertMode, SaleAccess Access);

/// <param name="Reason">Why the discount was given.</param>
internal sealed record DiscountApproval(Guid OverrideId, decimal ApprovedPercent, Guid ApprovedBy, string Reason);

/// <summary>
/// Completes a sale: stock, money, documents and audit in one transaction, once per <c>Idempotency-Key</c> (SPEC-06 §7.3).
/// <para>
/// Lock order: idempotency record, cash session, prescriptions and their items, patient (shared), batch balances, invoice number,
/// number of the controlled register.
/// The overrides are locked where they are needed, the one for a discount after the balances because it depends on the prices
/// of the batches. They can be used only by the owner of the locked cash session, so nobody else waits for them.
/// </para>
/// </summary>
public sealed class SaleCompletion(
    Db db, CartReader carts, DiscountApprovals approvals, LinkedPatients patients, IPrescriptionDispensing dispensing, CashLedger cash, ISettingsReader settings, IOrganizationDirectory organizations,
    IInventoryLedger inventory, IInventoryAllocation allocation, IDocumentNumbers numbers)
{
    public async Task<Result<SaleDetail>> CompleteAsync(Actor actor, Guid branchId, CompleteSaleInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(request);
        var reason = Text.Clean(input.DiscountReason);
        var errors = new List<(string, string)>();
        if (input.CashSessionId is null) errors.Add(("cashSessionId", "COMMON.REQUIRED"));
        if (input.ExpectedTotal is null) errors.Add(("expectedTotal", "COMMON.REQUIRED"));
        if (reason?.Length > 250) errors.Add(("discountReason", "COMMON.TOO_LONG"));
        if ((errors.Count > 0 ? Errors.Validation([.. errors]) : PaymentRules.Check(input.Payments ?? [])) is { } invalid)
        {
            return Result<SaleDetail>.Failure(invalid);
        }

        var context = await inventory.PrepareAsync(actor.OrganizationId, branchId, actor.UserId, actor.CorrelationId, ct);
        var sale = new SaleSettings(
            await settings.GetAsync(PharmacySettings.PricesIncludeTax, actor.OrganizationId, branchId, ct),
            await settings.GetAsync(PharmacySettings.EnforcePrescriptionForRxOnly, actor.OrganizationId, branchId, ct),
            await approvals.LimitsAsync(actor, ct),
            await organizations.GetSellerAsync(actor.OrganizationId, branchId, ct),
            await settings.GetAsync(PharmacySettings.AllergyAlertMode, actor.OrganizationId, null, ct),
            new SaleAccess(actor.OrganizationId, branchId, actor.UserId, actor.FullName, request.Endpoint, actor.CorrelationId));
        var completed = await db.TransactOnceAsync(request, s => CompleteAsync(s, actor, context, sale, input with { DiscountReason = reason }), ct);
        return completed.IsSuccess ? completed : Refuse(await patients.AnswerAsync(sale.Access, completed.Error!, ct));
    }

    /// <summary>Runs again after a deadlock, so everything it does must be in the session.</summary>
    private async Task<Result<SaleDetail>> CompleteAsync(DbSession s, Actor actor, StockContext context, SaleSettings sale, CompleteSaleInput input)
    {
        var (saleId, branchId) = (Guid.CreateVersion7(), context.BranchId);
        var session = await CashLedger.LockOpenAsync(s, actor, branchId, input.CashSessionId!.Value, ownOnly: true);
        if (!session.IsSuccess)
        {
            return Refuse(session.Error!);
        }

        var cart = await carts.ReadAsync(actor, branchId, input.Lines, input.InvoiceDiscount, s.Transaction, s.Ct);
        if (!cart.IsSuccess)
        {
            return Refuse(cart.Error!);
        }

        if (PrescriptionRules.Refusal(actor, cart.Value!, sale.EnforcePrescription) is { } prescriptionNeeded)
        {
            return Refuse(prescriptionNeeded);
        }

        var dispenser = context.For(actor);
        DispensingPlan? plan = null;
        if (PrescriptionRules.Linked(cart.Value!) is { Count: > 0 } linkedLines)
        {
            var check = await dispensing.LockAsync(s.Transaction!, dispenser, input.PatientId, linkedLines, s.Ct);
            if (check.Plan is null)
            {
                return Refuse(PrescriptionRules.Refusal(check.Refused));
            }

            plan = check.Plan;
        }

        // The patient of a prescription is the patient of the sale (FR-08-034), so the allergies are checked for them too.
        LinkedPatient? linked = null;
        if ((input.PatientId ?? plan?.PatientId) is { } patientId)
        {
            var link = await patients.LinkAsync(s, actor, sale.Access, patientId, [.. cart.Value!.Items.Select(i => i.Medicine.Id).Distinct()], input.AllergyAcknowledgements ?? [], input.AllergyOverrideId, sale.AllergyAlertMode, saleId,
                [.. cart.Value.Items.Select(i => i.PrescriptionItemId).OfType<Guid>().Distinct()]);
            if (!link.IsSuccess)
            {
                return Refuse(link.Error!);
            }

            linked = link.Value;
        }

        var allocated = await allocation.AllocateAsync(s.Transaction!, context, PricedSale.ToAllocate(cart.Value!), PricedSale.MayPickBatch(actor), s.Ct);
        if (allocated.Failure is { } shortage)
        {
            return Refuse(PricedSale.Refusal(shortage, cart.Value!));
        }

        var priced = PricedSale.Create(cart.Value!, allocated.Lines, sale.PricesIncludeTax);
        if (!priced.IsSuccess)
        {
            return Refuse(priced.Error!);
        }

        var amounts = priced.Value!.Amounts;
        if (amounts.Total != input.ExpectedTotal)
        {
            var limit = DiscountLimits.For(actor.Roles, sale.DiscountLimits, actor.CustomRoleDiscountPercent);
            return Refuse(SalesErrors.PriceMismatch(Quote.Of(priced.Value, limit, input.CartId, amounts.DiscountPercent > limit && input.OverrideId is null, [], [])));
        }

        var approval = await ApproveDiscountAsync(s, actor, branchId, saleId, amounts.DiscountPercent, sale.DiscountLimits, input);
        if (!approval.IsSuccess)
        {
            return Refuse(approval.Error!);
        }

        var payments = PaymentRules.Settle(amounts.Total, input.Payments?.OfType<Payment>().ToList() ?? []);
        if (!payments.IsSuccess)
        {
            return Refuse(payments.Error!);
        }

        var rows = SaleRows.Create(saleId, actor, context, input.CashSessionId.Value, sale.Seller, priced.Value, payments.Value!, approval.Value, input.DiscountReason, linked?.Patient, plan);
        if (await inventory.IssueAsync(s.Transaction!, context, StockIssue.Sale, saleId, [.. rows.Allocations.Select(a => new BatchQuantity(a.BatchId, a.QuantityBaseUnits, a.SaleLineId))], s.Ct) is { } refused)
        {
            return Refuse(refused.ToError());
        }

        if (payments.Value!.SingleOrDefault(p => p.Method == PaymentRules.Cash) is { } paidCash)
        {
            await cash.AppendAsync(s, actor, session.Value!, new CashMovement(CashMovementType.SaleCash, paidCash.Amount, "Sale", saleId, At: context.At));
        }

        // The numbers are the last locks, and nothing can be refused after them: they have no gaps, and other sales wait only for these inserts.
        var number = await numbers.NextAsync(s.Transaction!, context.OrganizationId, branchId, context.BranchCode, "INV", context.BusinessDate.Year, s.Ct);
        await rows.InsertAsync(s, number);
        await InvoiceSnapshots.StoreSaleAsync(s, rows, number);
        if (linked is not null)
        {
            await patients.StoreAsync(s, sale.Access, rows, linked);
        }

        if (plan is not null)
        {
            var medicines = cart.Value!.Items.Select(i => i.Medicine).DistinctBy(m => m.Id).ToDictionary(m => m.Id);
            await dispensing.RecordAsync(s.Transaction!, dispenser, plan, saleId, number, [.. rows.Lines.Where(l => l.PrescriptionItemId is not null).SelectMany(l => rows.Allocations.Where(a => a.SaleLineId == l.Id).Select(a => new DispensedBatch(
                l.PrescriptionItemId!.Value, l.Id, a.Id, a.BatchId, a.BatchNumber, a.ExpiryDate, l.MedicineId, l.MedicineNameEn, l.MedicineNameAr, medicines[l.MedicineId].StrengthText, l.IsControlled, a.QuantityBaseUnits)))],
                () => inventory.GetOnHandAsync(s.Transaction!, context, [.. medicines.Values.Where(m => m.IsControlled).Select(m => m.Id)], s.Ct), s.Ct);
        }

        await AuditAsync(s, actor, branchId, input.CashSessionId.Value, number, rows, approval.Value);
        return Result<SaleDetail>.Success((await SaleReader.FindAsync(s, actor.OrganizationId, branchId, saleId, withCosts: false))!);
    }

    /// <summary>Null when the discount is within the user's own limit.</summary>
    private async Task<Result<DiscountApproval?>> ApproveDiscountAsync(
        DbSession s, Actor actor, Guid branchId, Guid saleId, decimal percent, IReadOnlyDictionary<string, decimal> limits, CompleteSaleInput input)
    {
        var approved = await approvals.ApproveAsync(s.Transaction!, actor, branchId, percent, new DiscountOverrideInput(input.OverrideId, input.CartId, input.ApprovedDiscountPercent), limits, saleId, s.Ct);
        if (approved.Value is not { } manager)
        {
            return approved.IsSuccess ? Result<DiscountApproval?>.Success(null) : Result<DiscountApproval?>.Failure(approved.Error!);
        }

        return (input.DiscountReason ?? manager.Reason) is { } reason
            ? Result<DiscountApproval?>.Success(new DiscountApproval(input.OverrideId!.Value, input.ApprovedDiscountPercent!.Value, manager.ApprovedByUserId, reason))
            : Result<DiscountApproval?>.Failure(Errors.Validation(("discountReason", "SALES.REASON_REQUIRED")));
    }

    private static async Task AuditAsync(DbSession s, Actor actor, Guid branchId, Guid cashSessionId, string number, SaleRows rows, DiscountApproval? approval)
    {
        var sale = rows.Sale;
        await s.AuditAsync(actor, "SALES.SALE_COMPLETED", "Sale", sale.Id,
            after: new { invoiceNumber = number, sale.TotalAmount, paymentMethods = rows.Payments.Select(p => p.Method).Distinct(), cashSessionId, lines = rows.Lines.Count, sale.DiscountPercent }, branchId: branchId);
        foreach (var line in rows.Lines.Where(PrescriptionRules.IsSoldWithoutPrescription))
        {
            await s.AuditAsync(actor, "SALES.RX_ONLY_SOLD_WITHOUT_PRESCRIPTION", "Sale", sale.Id, after: new { invoiceNumber = number, saleLineId = line.Id, line.MedicineId, line.QuantityBaseUnits }, branchId: branchId);
        }

        if (approval is not null)
        {
            await s.AuditAsync(actor, "SALES.DISCOUNT_OVERRIDE_APPROVED", "Sale", sale.Id,
                after: new { invoiceNumber = number, sale.DiscountPercent, approval.ApprovedPercent, requestedBy = actor.UserId, approval.ApprovedBy, approval.Reason, approval.OverrideId }, branchId: branchId);
        }
    }

    private static Result<SaleDetail> Refuse(Error error) => Result<SaleDetail>.Failure(error);
}
