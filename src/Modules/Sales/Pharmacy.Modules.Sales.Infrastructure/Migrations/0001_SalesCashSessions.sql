-- Cash sessions and their cash ledger (US-06-08 to US-06-11).
CREATE SCHEMA sales;

-- User names are kept as they were, so a Z-report never changes (BR-09-010).
CREATE TABLE sales.cash_sessions (
    id                     uuid          PRIMARY KEY,
    organization_id        uuid          NOT NULL,
    branch_id              uuid          NOT NULL,
    user_id                uuid          NOT NULL,
    user_name              varchar(200)  NOT NULL,
    status                 varchar(10)   NOT NULL DEFAULT 'Open' CHECK (status IN ('Open', 'Closed')),
    opened_at              timestamptz   NOT NULL,
    opening_business_date  date          NOT NULL,
    opening_float          numeric(19,2) NOT NULL CHECK (opening_float >= 0),
    closed_at              timestamptz,
    closed_by_user_id      uuid,
    closed_by_name         varchar(200),
    closing_type           varchar(10)   CHECK (closing_type IN ('Normal', 'Forced')),
    counted_cash           numeric(19,2) CHECK (counted_cash >= 0),
    denomination_breakdown jsonb,
    expected_cash          numeric(19,2),
    variance               numeric(19,2),
    variance_note          varchar(250),
    force_close_reason     varchar(250),
    CONSTRAINT uq_cash_sessions_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_cash_sessions_branch_id UNIQUE (organization_id, branch_id, id),
    CONSTRAINT ck_cash_sessions_closing CHECK (
        CASE status WHEN 'Open' THEN num_nonnulls(closed_at, closed_by_user_id, closed_by_name, closing_type, counted_cash, expected_cash, variance) = 0
                    ELSE num_nulls(closed_at, closed_by_user_id, closed_by_name, closing_type, counted_cash, expected_cash, variance) = 0 END),
    CONSTRAINT ck_cash_sessions_variance CHECK (variance = counted_cash - expected_cash),
    CONSTRAINT ck_cash_sessions_forced CHECK ((closing_type IS NOT DISTINCT FROM 'Forced') = (force_close_reason IS NOT NULL)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, closed_by_user_id) REFERENCES identity.users (organization_id, id)
);
-- One open session per user and branch, also for simultaneous requests (BR-06-003).
CREATE UNIQUE INDEX uq_cash_sessions_open ON sales.cash_sessions (organization_id, branch_id, user_id) WHERE status = 'Open';
CREATE INDEX ix_cash_sessions_branch_time ON sales.cash_sessions (organization_id, branch_id, opened_at DESC);

-- A closed session is final (BR-G-26) and no session is ever deleted (BR-G-34).
CREATE FUNCTION sales.cash_session_is_final() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND OLD.status = 'Open' THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'sales.cash_sessions: % is not allowed', TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER cash_sessions_final BEFORE UPDATE OR DELETE ON sales.cash_sessions
    FOR EACH ROW EXECUTE FUNCTION sales.cash_session_is_final();
CREATE TRIGGER cash_sessions_no_truncate BEFORE TRUNCATE ON sales.cash_sessions
    FOR EACH STATEMENT EXECUTE FUNCTION sales.cash_session_is_final();

-- Append-only ledger: the expected cash of a session is always the sum of its movements (BR-06-028).
CREATE TABLE sales.cash_movements (
    id                   uuid          PRIMARY KEY,
    organization_id      uuid          NOT NULL,
    branch_id            uuid          NOT NULL,
    cash_session_id      uuid          NOT NULL,
    type                 varchar(20)   NOT NULL,
    amount               numeric(19,2) NOT NULL,
    reason_category      varchar(30)   CHECK (reason_category IN ('FloatTopUp', 'BankDeposit', 'PettyExpense', 'ChangeExchange', 'Other')),
    note                 varchar(250),
    source_document_type varchar(30)   NOT NULL,
    source_document_id   uuid          NOT NULL,
    business_date        date          NOT NULL,
    occurred_at          timestamptz   NOT NULL,
    user_id              uuid          NOT NULL,
    CONSTRAINT uq_cash_movements_org_id UNIQUE (organization_id, id),
    -- Money into the drawer is positive, money out is negative. Only the opening float can be zero.
    CONSTRAINT ck_cash_movements_amount CHECK (
        CASE WHEN type = 'OpeningFloat' THEN amount >= 0
             WHEN type IN ('SaleCash', 'CashIn') THEN amount > 0
             WHEN type IN ('SaleVoid', 'RefundCash', 'CashOut') THEN amount < 0
             ELSE false END),
    CONSTRAINT ck_cash_movements_reason CHECK (type NOT IN ('CashIn', 'CashOut') OR (reason_category IS NOT NULL AND note IS NOT NULL)),
    FOREIGN KEY (organization_id, branch_id, cash_session_id) REFERENCES sales.cash_sessions (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_cash_movements_session ON sales.cash_movements (organization_id, cash_session_id, occurred_at);

CREATE FUNCTION sales.append_only() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION '%.% is append-only (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER cash_movements_no_update_delete BEFORE UPDATE OR DELETE ON sales.cash_movements
    FOR EACH ROW EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER cash_movements_no_truncate BEFORE TRUNCATE ON sales.cash_movements
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
