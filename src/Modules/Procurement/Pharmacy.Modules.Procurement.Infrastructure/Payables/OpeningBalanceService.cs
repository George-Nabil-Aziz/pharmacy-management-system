using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Procurement.Infrastructure.Suppliers;

namespace Pharmacy.Modules.Procurement.Infrastructure.Payables;

/// <param name="Amount">Positive when the pharmacy owes the supplier, negative when the supplier owes the pharmacy.</param>
/// <param name="Reference">For example the statement of the supplier it was taken from.</param>
public sealed record OpeningBalanceInput(decimal? Amount, DateOnly? AsOfDate, string? Reference);

public sealed record OpeningBalanceView(Guid SupplierId, Guid BranchId, decimal Amount, DateOnly AsOfDate, string? Reference);

/// <summary>What was owed before the system was used: once for a supplier in a branch, before anything else (US-05-20, VR-05-031).</summary>
public sealed class OpeningBalanceService(Db db, TimeProvider clock)
{
    private static readonly Error Exists = new("PROCUREMENT.OPENING_BALANCE_EXISTS", "The account of this supplier in this branch already has entries.", ErrorKind.Conflict);

    public async Task<Result<OpeningBalanceView>> RecordAsync(Actor actor, Guid branchId, Guid supplierId, OpeningBalanceInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var today = new BusinessCalendar(clock).BusinessDateNow(actor.Branches.First(b => b.Id == branchId).TimeZone);
        var reference = Text.Clean(input.Reference);
        var errors = new List<(string, string)>();
        if (input.Amount is null or 0 or < -100_000_000 or > 100_000_000 || decimal.Round(input.Amount.Value, 2) != input.Amount) errors.Add(("amount", "PROCUREMENT.OPENING_BALANCE_INVALID"));
        if (input.AsOfDate is null || input.AsOfDate > today) errors.Add(("asOfDate", "PROCUREMENT.OPENING_BALANCE_DATE_INVALID"));
        if (reference is { Length: > 100 }) errors.Add(("reference", "COMMON.TOO_LONG"));
        if (errors.Count > 0)
        {
            return Result<OpeningBalanceView>.Failure(Errors.Validation([.. errors]));
        }

        return await db.TransactOnceAsync(request, async s =>
        {
            if (!await SupplierService.ExistsAsync(s, actor.OrganizationId, supplierId))
            {
                return Result<OpeningBalanceView>.Failure(SupplierService.NotFound);
            }

            // Under the lock, so that no invoice or payment gets in between the check and the entry.
            await SupplierLedger.LockAsync(s, actor.OrganizationId, branchId, supplierId);
            if (await s.ScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM procurement.supplier_ledger_entries WHERE organization_id = @o AND branch_id = @b AND supplier_id = @supplier)",
                ("o", actor.OrganizationId), ("b", branchId), ("supplier", supplierId)))
            {
                return Result<OpeningBalanceView>.Failure(Exists);
            }

            var opening = new OpeningBalanceView(supplierId, branchId, input.Amount!.Value, input.AsOfDate!.Value, reference);
            await SupplierLedger.AppendAsync(s, actor, new(branchId, supplierId, LedgerEntryType.OpeningBalance, opening.Amount, null, null, reference, opening.AsOfDate, clock.GetUtcNow()));
            await s.AuditAsync(actor, "PROCUREMENT.SUPPLIER_OPENING_BALANCE_RECORDED", "Supplier", supplierId, after: new { opening.Amount, opening.AsOfDate, opening.Reference }, branchId: branchId);
            return Result<OpeningBalanceView>.Success(opening);
        }, ct);
    }
}
