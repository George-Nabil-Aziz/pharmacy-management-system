-- Expense categories and expenses (US-09-14, US-09-15). The approval of large expenses comes with US-09-16; until then every expense counts at once.
CREATE SCHEMA finance;

CREATE TABLE finance.expense_categories (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL REFERENCES org.organizations (id),
    name_ar         varchar(100) NOT NULL,
    name_en         varchar(100) NOT NULL,
    is_active       boolean      NOT NULL DEFAULT true,
    deactivated_at  timestamptz,
    created_at      timestamptz  NOT NULL,
    created_by      uuid         NOT NULL,
    updated_at      timestamptz  NOT NULL,
    updated_by      uuid         NOT NULL,
    CONSTRAINT uq_expense_categories_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_expense_categories_active CHECK (is_active = (deactivated_at IS NULL)),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
CREATE UNIQUE INDEX uq_expense_categories_name_ar ON finance.expense_categories (organization_id, lower(name_ar));
CREATE UNIQUE INDEX uq_expense_categories_name_en ON finance.expense_categories (organization_id, lower(name_en));

CREATE TABLE finance.expenses (
    id                      uuid          PRIMARY KEY,
    organization_id         uuid          NOT NULL,
    branch_id               uuid          NOT NULL,
    expense_category_id     uuid          NOT NULL,
    amount                  numeric(19,2) NOT NULL CHECK (amount > 0 AND amount <= 9999999.99),
    expense_date            date          NOT NULL,
    payment_method          varchar(16)   NOT NULL CHECK (payment_method IN ('Cash', 'Card', 'BankTransfer', 'MobileWallet', 'Other')),
    payment_source          varchar(16)   NOT NULL CHECK (payment_source IN ('CashDrawer', 'External')),
    cash_session_id         uuid,
    description             varchar(500)  NOT NULL,
    reference_number        varchar(50),
    status                  varchar(16)   NOT NULL DEFAULT 'Approved' CHECK (status IN ('Approved', 'Reversed')),
    recorded_at             timestamptz   NOT NULL,
    recorded_by             uuid          NOT NULL,
    recorded_by_name        varchar(200)  NOT NULL, -- as it was then
    reversed_at             timestamptz,
    reversed_by             uuid,
    reversed_by_name        varchar(200),
    reversal_business_date  date,
    reversal_reason         varchar(500),
    reversal_cash_session_id uuid,
    CONSTRAINT uq_expenses_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_expenses_drawer CHECK ((payment_source = 'CashDrawer') = (cash_session_id IS NOT NULL) AND (payment_source <> 'CashDrawer' OR payment_method = 'Cash')),
    CONSTRAINT ck_expenses_reversal CHECK (num_nonnulls(reversed_at, reversed_by, reversed_by_name, reversal_business_date, reversal_reason) = CASE status WHEN 'Reversed' THEN 5 ELSE 0 END
        AND (reversal_cash_session_id IS NOT NULL) = (status = 'Reversed' AND payment_source = 'CashDrawer')),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, expense_category_id) REFERENCES finance.expense_categories (organization_id, id),
    FOREIGN KEY (organization_id, branch_id, cash_session_id) REFERENCES sales.cash_sessions (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, branch_id, reversal_cash_session_id) REFERENCES sales.cash_sessions (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, recorded_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, reversed_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_expenses_date ON finance.expenses (organization_id, branch_id, expense_date DESC);
CREATE INDEX ix_expenses_reversal_date ON finance.expenses (organization_id, branch_id, reversal_business_date) WHERE reversal_business_date IS NOT NULL;
CREATE INDEX ix_expenses_category ON finance.expenses (organization_id, expense_category_id);

-- An expense that counts is never edited (BR-09-011). It is reversed once, and nothing else changes then.
CREATE FUNCTION finance.expense_is_final() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    reversal text[] := ARRAY['status', 'reversed_at', 'reversed_by', 'reversed_by_name', 'reversal_business_date', 'reversal_reason', 'reversal_cash_session_id'];
BEGIN
    IF TG_OP = 'UPDATE' AND OLD.status = 'Approved' AND to_jsonb(NEW) - reversal = to_jsonb(OLD) - reversal THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'finance.expenses: % is not allowed', TG_OP USING ERRCODE = 'restrict_violation';
END $$;
CREATE TRIGGER expenses_final BEFORE UPDATE OR DELETE ON finance.expenses FOR EACH ROW EXECUTE FUNCTION finance.expense_is_final();

-- Receipts and invoices of an expense. They are never removed.
CREATE TABLE finance.expense_attachments (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL,
    expense_id      uuid         NOT NULL,
    file_id         uuid         NOT NULL,
    content_type    varchar(100) NOT NULL,
    size_bytes      bigint       NOT NULL,
    created_at      timestamptz  NOT NULL,
    created_by      uuid         NOT NULL,
    CONSTRAINT uq_expense_attachments_org_id UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, expense_id) REFERENCES finance.expenses (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_expense_attachments_expense ON finance.expense_attachments (organization_id, expense_id);
CREATE FUNCTION finance.append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION '%.% is append-only (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END $$;
CREATE TRIGGER expense_attachments_append_only BEFORE UPDATE OR DELETE ON finance.expense_attachments FOR EACH ROW EXECUTE FUNCTION finance.append_only();
