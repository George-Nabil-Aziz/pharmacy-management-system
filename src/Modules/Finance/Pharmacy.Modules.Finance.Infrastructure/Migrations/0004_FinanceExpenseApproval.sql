-- The approval of large expenses (US-09-16). A waiting expense counts nowhere and has paid nothing; it is then approved or rejected, once, by somebody else.
ALTER TABLE finance.expenses
    ADD COLUMN approved_at      timestamptz, -- only for an expense that had to wait
    ADD COLUMN approved_by      uuid,
    ADD COLUMN approved_by_name varchar(200),
    ADD COLUMN rejected_at      timestamptz,
    ADD COLUMN rejected_by      uuid,
    ADD COLUMN rejected_by_name varchar(200),
    ADD COLUMN rejection_reason varchar(500),
    DROP CONSTRAINT expenses_status_check,
    DROP CONSTRAINT ck_expenses_drawer,
    ADD CONSTRAINT ck_expenses_status CHECK (status IN ('PendingApproval', 'Approved', 'Rejected', 'Reversed')),
    ADD CONSTRAINT ck_expenses_drawer CHECK ((payment_source = 'CashDrawer' AND status IN ('Approved', 'Reversed')) = (cash_session_id IS NOT NULL) AND (payment_source <> 'CashDrawer' OR payment_method = 'Cash')),
    ADD CONSTRAINT ck_expenses_approval CHECK (num_nonnulls(approved_at, approved_by, approved_by_name) IN (0, 3) AND (approved_at IS NULL OR status IN ('Approved', 'Reversed')) AND approved_by <> recorded_by),
    ADD CONSTRAINT ck_expenses_rejection CHECK (num_nonnulls(rejected_at, rejected_by, rejected_by_name, rejection_reason) = CASE status WHEN 'Rejected' THEN 4 ELSE 0 END AND rejected_by <> recorded_by),
    ADD FOREIGN KEY (organization_id, approved_by) REFERENCES identity.users (organization_id, id),
    ADD FOREIGN KEY (organization_id, rejected_by) REFERENCES identity.users (organization_id, id);
CREATE INDEX ix_expenses_waiting ON finance.expenses (organization_id, branch_id) WHERE status = 'PendingApproval';

-- What was recorded never changes. The only steps are the decision about a waiting expense, and one reversal.
CREATE OR REPLACE FUNCTION finance.expense_is_final() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    step text[];
BEGIN
    IF TG_OP = 'UPDATE' THEN
        step := CASE OLD.status || ' ' || NEW.status
            WHEN 'PendingApproval Approved' THEN ARRAY['status', 'cash_session_id', 'approved_at', 'approved_by', 'approved_by_name']
            WHEN 'PendingApproval Rejected' THEN ARRAY['status', 'rejected_at', 'rejected_by', 'rejected_by_name', 'rejection_reason']
            WHEN 'Approved Reversed' THEN ARRAY['status', 'reversed_at', 'reversed_by', 'reversed_by_name', 'reversal_business_date', 'reversal_reason', 'reversal_cash_session_id']
        END;
        IF step IS NOT NULL AND to_jsonb(NEW) - step = to_jsonb(OLD) - step AND (NEW.status <> 'Approved' OR NEW.approved_at IS NOT NULL) THEN
            RETURN NEW;
        END IF;
    END IF;
    RAISE EXCEPTION 'finance.expenses: % is not allowed', TG_OP USING ERRCODE = 'restrict_violation';
END $$;
