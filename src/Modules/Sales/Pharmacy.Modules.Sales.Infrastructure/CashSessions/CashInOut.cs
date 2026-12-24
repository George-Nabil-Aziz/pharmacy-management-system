using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Audit;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <param name="Type"><c>CashIn</c> or <c>CashOut</c>.</param>
/// <param name="Amount">Positive in both cases.</param>
public sealed record CashInOutInput(string? Type, decimal? Amount, string? ReasonCategory, string? Note);

/// <summary>Cash added to or taken from a drawer outside a sale (US-06-09).</summary>
public sealed class CashInOut(Db db, CashLedger ledger)
{
    private static readonly Error ExceedsAvailable = new("SALES.CASH_OUT_EXCEEDS_AVAILABLE", "There is not that much cash in the drawer.", ErrorKind.Unprocessable);

    /// <summary>The answer has no balance: the user can be the cashier who later counts the drawer.</summary>
    public async Task<Result<CashMovementView>> RecordAsync(Actor actor, Guid branchId, Guid sessionId, CashInOutInput input, IdempotentRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(input);
        var note = Text.Clean(input.Note);
        var errors = new List<(string, string)>();
        if (input.Type is not (nameof(CashMovementType.CashIn) or nameof(CashMovementType.CashOut))) errors.Add(("type", "COMMON.VALUE_INVALID"));
        if (!CashRules.IsMovementAmount(input.Amount)) errors.Add(("amount", "SALES.AMOUNT_INVALID"));
        if (input.ReasonCategory is not ("FloatTopUp" or "BankDeposit" or "PettyExpense" or "ChangeExchange" or "Other")) errors.Add(("reasonCategory", "COMMON.VALUE_INVALID"));
        if (note is not { Length: >= 5 and <= 250 }) errors.Add(("note", "SALES.NOTE_INVALID"));
        if (errors.Count > 0)
        {
            return Result<CashMovementView>.Failure(Errors.Validation([.. errors]));
        }

        var (type, amount) = (Enum.Parse<CashMovementType>(input.Type!), input.Amount!.Value);
        return await db.TransactOnceAsync(request, async s =>
        {
            var session = await CashLedger.LockOpenAsync(s, actor, branchId, sessionId, ownOnly: false);
            if (!session.IsSuccess)
            {
                return Result<CashMovementView>.Failure(session.Error!);
            }

            if (type == CashMovementType.CashOut && amount > await CashLedger.ExpectedCashAsync(s, actor, session.Value!))
            {
                return Result<CashMovementView>.Failure(ExceedsAvailable);
            }

            var movement = await ledger.AppendAsync(s, actor, session.Value!, new CashMovement(type, amount, "CashSession", sessionId, input.ReasonCategory, note));
            await s.AuditAsync(actor, "FINANCE.CASH_MOVEMENT_RECORDED", "CashMovement", movement.Id,
                after: new { cashSessionId = sessionId, movement.Type, movement.Amount, movement.ReasonCategory, movement.Note }, branchId: branchId);
            return Result<CashMovementView>.Success(movement);
        }, ct);
    }
}
