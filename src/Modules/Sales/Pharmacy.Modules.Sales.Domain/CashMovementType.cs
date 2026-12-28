namespace Pharmacy.Modules.Sales.Domain;

/// <summary>Why cash enters or leaves a drawer. The names are stored in <c>sales.cash_movements</c>.</summary>
public enum CashMovementType
{
    OpeningFloat,
    SaleCash,
    SaleVoid,
    RefundCash,
    CashIn,
    CashOut,
    ExpensePayout,
    ExpensePayoutReversal,
}

public static class CashMovementTypes
{
    /// <summary>The ledger amount of a movement: negative when the cash leaves the drawer (BR-06-028).</summary>
    public static decimal LedgerAmount(this CashMovementType type, decimal amount)
        => type is CashMovementType.SaleVoid or CashMovementType.RefundCash or CashMovementType.CashOut or CashMovementType.ExpensePayout ? -amount : amount;
}
