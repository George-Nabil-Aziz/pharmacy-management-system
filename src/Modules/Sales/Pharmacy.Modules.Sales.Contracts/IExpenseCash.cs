using System.Data.Common;

namespace Pharmacy.Modules.Sales.Contracts;

/// <param name="TimeZone">Of the branch; it decides the business date of the movement.</param>
/// <param name="UserId">The money goes through the own open cash session of this user.</param>
/// <param name="Amount">Positive.</param>
/// <param name="At">The time of the expense or its reversal, so that both have the same business date.</param>
public sealed record ExpenseCash(Guid OrganizationId, Guid BranchId, string TimeZone, Guid UserId, Guid ExpenseId, decimal Amount, DateTimeOffset At);

public enum ExpenseCashRefusal
{
    /// <summary>The user has no open cash session in the branch.</summary>
    NoOpenSession,

    /// <summary>There is less cash in the drawer than the expense.</summary>
    NotEnoughCash,
}

/// <param name="CashSessionId">The session that paid or got the money; null when it was refused.</param>
public sealed record ExpenseCashResult(Guid? CashSessionId, ExpenseCashRefusal? Refusal);

/// <summary>
/// Cash of expenses in the drawers (FR-09-036, FR-09-037). The movement is part of the caller's transaction, and the session stays locked
/// until it ends: the money is in the expected cash of the closing, or it is refused.
/// </summary>
public interface IExpenseCash
{
    Task<ExpenseCashResult> PayAsync(DbTransaction transaction, ExpenseCash expense, CancellationToken cancellationToken);

    /// <summary>Puts the money of a reversed expense into a drawer. It needs no session that paid it, because that one may be closed.</summary>
    Task<ExpenseCashResult> PutBackAsync(DbTransaction transaction, ExpenseCash expense, CancellationToken cancellationToken);
}
