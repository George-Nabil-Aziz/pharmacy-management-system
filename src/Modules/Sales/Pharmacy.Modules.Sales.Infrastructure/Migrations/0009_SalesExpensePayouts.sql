-- Expenses paid from a drawer, and their reversal (US-09-15). Finance records the expense, this module the cash.
ALTER TABLE sales.cash_movements ALTER COLUMN type TYPE varchar(30);
ALTER TABLE sales.cash_movements DROP CONSTRAINT ck_cash_movements_amount;
ALTER TABLE sales.cash_movements ADD CONSTRAINT ck_cash_movements_amount CHECK (
    CASE WHEN type = 'OpeningFloat' THEN amount >= 0
         WHEN type IN ('SaleCash', 'CashIn', 'ExpensePayoutReversal') THEN amount > 0
         WHEN type IN ('SaleVoid', 'RefundCash', 'CashOut', 'ExpensePayout') THEN amount < 0
         ELSE false END);
-- An expense leaves the drawer once and comes back at most once.
CREATE UNIQUE INDEX uq_cash_movements_expense ON sales.cash_movements (organization_id, source_document_id, type) WHERE type IN ('ExpensePayout', 'ExpensePayoutReversal');
