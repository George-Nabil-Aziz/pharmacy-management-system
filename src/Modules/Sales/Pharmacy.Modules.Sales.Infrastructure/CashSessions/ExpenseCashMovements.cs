using System.Data.Common;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.Modules.Sales.Contracts;
using Pharmacy.Modules.Sales.Domain;

namespace Pharmacy.Modules.Sales.Infrastructure.CashSessions;

/// <summary>Expenses that Finance pays from a drawer, and their reversal.</summary>
public sealed class ExpenseCashMovements(CashLedger ledger) : IExpenseCash
{
    public Task<ExpenseCashResult> PayAsync(DbTransaction transaction, ExpenseCash expense, CancellationToken cancellationToken) => MoveAsync(transaction, expense, CashMovementType.ExpensePayout, cancellationToken);

    public Task<ExpenseCashResult> PutBackAsync(DbTransaction transaction, ExpenseCash expense, CancellationToken cancellationToken) => MoveAsync(transaction, expense, CashMovementType.ExpensePayoutReversal, cancellationToken);

    private async Task<ExpenseCashResult> MoveAsync(DbTransaction transaction, ExpenseCash expense, CashMovementType type, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(expense);
        var s = DbSession.Join(transaction, ct);
        if (await CashLedger.LockOwnOpenAsync(s, expense.OrganizationId, expense.BranchId, expense.UserId) is not { } session)
        {
            return new ExpenseCashResult(null, ExpenseCashRefusal.NoOpenSession);
        }

        if (type == CashMovementType.ExpensePayout && expense.Amount > await CashLedger.ExpectedCashAsync(s, expense.OrganizationId, session))
        {
            return new ExpenseCashResult(null, ExpenseCashRefusal.NotEnoughCash);
        }

        await ledger.AppendAsync(s, expense.OrganizationId, expense.UserId, expense.TimeZone, session, new CashMovement(type, expense.Amount, "Expense", expense.ExpenseId, At: expense.At));
        return new ExpenseCashResult(session.Id, null);
    }
}
