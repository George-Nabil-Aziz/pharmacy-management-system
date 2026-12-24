-- Returns of completed sales with their refunds (US-06-21 to US-06-24). A return waits for an approval or is completed at once.
-- The quantities of a waiting return are already counted in sale_lines and sale_line_allocations, so nobody can return them twice;
-- a rejection takes them out again.
CREATE TABLE sales.sales_returns (
    id                   uuid          PRIMARY KEY,
    organization_id      uuid          NOT NULL,
    branch_id            uuid          NOT NULL,
    sale_id              uuid          NOT NULL,
    status               varchar(20)   NOT NULL CHECK (status IN ('PendingApproval', 'Completed', 'Rejected')),
    return_number        varchar(40),
    business_date        date          NOT NULL, -- of the completion, or of the request while there is none
    reason               varchar(250)  NOT NULL,
    out_of_window        boolean       NOT NULL,
    override_reason      varchar(250), -- why it is accepted after the return window
    refund_total         numeric(19,2) NOT NULL,
    tax_refund_total     numeric(19,2) NOT NULL,
    created_at           timestamptz   NOT NULL,
    created_by           uuid          NOT NULL,
    created_by_name      varchar(200)  NOT NULL,
    completed_at         timestamptz,
    cash_session_id      uuid, -- the drawer that paid the refund
    approved_at          timestamptz,
    approved_by          uuid,
    approval_override_id uuid,
    rejected_at          timestamptz,
    rejected_by          uuid,
    rejection_reason     varchar(250),
    CONSTRAINT uq_sales_returns_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_sales_returns_number UNIQUE (organization_id, branch_id, return_number),
    CONSTRAINT ck_sales_returns_total CHECK (0 <= tax_refund_total AND tax_refund_total <= refund_total),
    CONSTRAINT ck_sales_returns_window CHECK (NOT out_of_window OR override_reason IS NOT NULL),
    CONSTRAINT ck_sales_returns_completed CHECK (num_nonnulls(return_number, completed_at, cash_session_id) = CASE status WHEN 'Completed' THEN 3 ELSE 0 END),
    CONSTRAINT ck_sales_returns_approved CHECK (CASE WHEN status = 'Completed' THEN num_nonnulls(approved_at, approved_by) IN (0, 2) AND (approval_override_id IS NULL OR approved_by IS NOT NULL)
        ELSE num_nonnulls(approved_at, approved_by, approval_override_id) = 0 END),
    CONSTRAINT ck_sales_returns_rejected CHECK (num_nonnulls(rejected_at, rejected_by, rejection_reason) = CASE status WHEN 'Rejected' THEN 3 ELSE 0 END),
    CONSTRAINT ck_sales_returns_second_person CHECK (approved_by <> created_by AND rejected_by <> created_by),
    FOREIGN KEY (organization_id, branch_id, sale_id) REFERENCES sales.sales (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, branch_id, cash_session_id) REFERENCES sales.cash_sessions (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, approved_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, rejected_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, approval_override_id) REFERENCES identity.manager_overrides (organization_id, id)
);
CREATE INDEX ix_sales_returns_sale ON sales.sales_returns (organization_id, sale_id);
CREATE INDEX ix_sales_returns_branch_time ON sales.sales_returns (organization_id, branch_id, created_at DESC, id);
CREATE INDEX ix_sales_returns_session ON sales.sales_returns (organization_id, cash_session_id);

-- One line for each batch of a sale line that comes back.
CREATE TABLE sales.sales_return_lines (
    id                        uuid          PRIMARY KEY,
    organization_id           uuid          NOT NULL,
    sales_return_id           uuid          NOT NULL,
    line_number               integer       NOT NULL CHECK (line_number > 0),
    sale_line_id              uuid          NOT NULL,
    sale_line_allocation_id   uuid          NOT NULL,
    batch_id                  uuid          NOT NULL,
    quantity_base_units       integer       NOT NULL CHECK (quantity_base_units > 0),
    refund_amount             numeric(19,2) NOT NULL,
    tax_refund_amount         numeric(19,2) NOT NULL,
    unit_cost                 numeric(19,4) NOT NULL CHECK (unit_cost >= 0),
    cost_amount               numeric(19,2) GENERATED ALWAYS AS (round(quantity_base_units * unit_cost, 2)) STORED,
    disposition               varchar(20)   NOT NULL DEFAULT 'PendingInspection' CHECK (disposition IN ('PendingInspection', 'Restocked', 'Discarded')),
    disposition_at            timestamptz,
    disposition_business_date date, -- net cost of goods and return loss belong to this day (SPEC-09)
    disposition_by            uuid,
    disposition_note          varchar(250),
    CONSTRAINT uq_sales_return_lines_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_sales_return_lines_number UNIQUE (sales_return_id, line_number),
    CONSTRAINT uq_sales_return_lines_allocation UNIQUE (sales_return_id, sale_line_allocation_id),
    CONSTRAINT ck_sales_return_lines_refund CHECK (0 <= tax_refund_amount AND tax_refund_amount <= refund_amount),
    CONSTRAINT ck_sales_return_lines_disposition CHECK (CASE disposition WHEN 'PendingInspection' THEN num_nonnulls(disposition_at, disposition_business_date, disposition_by, disposition_note) = 0
        ELSE num_nulls(disposition_at, disposition_business_date, disposition_by) = 0 END),
    FOREIGN KEY (organization_id, sales_return_id) REFERENCES sales.sales_returns (organization_id, id),
    FOREIGN KEY (organization_id, sale_line_id) REFERENCES sales.sale_lines (organization_id, id),
    FOREIGN KEY (organization_id, sale_line_allocation_id) REFERENCES sales.sale_line_allocations (organization_id, id),
    FOREIGN KEY (organization_id, batch_id) REFERENCES inventory.batches (organization_id, id),
    FOREIGN KEY (organization_id, disposition_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_sales_return_lines_sale_line ON sales.sales_return_lines (organization_id, sale_line_id);
CREATE INDEX ix_sales_return_lines_pending ON sales.sales_return_lines (organization_id, sales_return_id) WHERE disposition = 'PendingInspection';

CREATE TABLE sales.refunds (
    id                 uuid          PRIMARY KEY,
    organization_id    uuid          NOT NULL,
    branch_id          uuid          NOT NULL,
    sales_return_id    uuid          NOT NULL,
    sequence           integer       NOT NULL CHECK (sequence > 0),
    method             varchar(10)   NOT NULL CHECK (method IN ('Cash', 'Card')),
    amount             numeric(19,2) NOT NULL CHECK (amount > 0),
    terminal_reference varchar(40),
    cash_session_id    uuid          NOT NULL,
    override_id        uuid, -- the approval for another method than the sale was paid with
    created_at         timestamptz   NOT NULL,
    created_by         uuid          NOT NULL,
    CONSTRAINT uq_refunds_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_refunds_sequence UNIQUE (sales_return_id, sequence),
    CONSTRAINT ck_refunds_reference CHECK ((method = 'Card') = (terminal_reference IS NOT NULL)),
    FOREIGN KEY (organization_id, sales_return_id) REFERENCES sales.sales_returns (organization_id, id),
    FOREIGN KEY (organization_id, branch_id, cash_session_id) REFERENCES sales.cash_sessions (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, override_id) REFERENCES identity.manager_overrides (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id)
);

CREATE INDEX ix_refunds_session ON sales.refunds (organization_id, cash_session_id);

-- Like sale_print_records.
CREATE TABLE sales.sales_return_print_records (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL,
    sales_return_id uuid        NOT NULL,
    copy_number     integer     NOT NULL CHECK (copy_number >= 0),
    format          varchar(20) NOT NULL CHECK (format IN ('Thermal80mm', 'A4')),
    language        varchar(2)  NOT NULL CHECK (language IN ('ar', 'en')),
    printed_at      timestamptz NOT NULL,
    printed_by      uuid        NOT NULL,
    CONSTRAINT uq_sales_return_print_records_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_sales_return_print_records_copy UNIQUE (sales_return_id, copy_number),
    FOREIGN KEY (organization_id, sales_return_id) REFERENCES sales.sales_returns (organization_id, id),
    FOREIGN KEY (organization_id, printed_by) REFERENCES identity.users (organization_id, id)
);

-- A waiting return is decided once. After that only the inspection of its lines is open, also once for each line (BR-06-024).
CREATE TRIGGER sales_returns_immutable BEFORE UPDATE OR DELETE ON sales.sales_returns
    FOR EACH ROW EXECUTE FUNCTION sales.only_these_columns_change('status', 'return_number', 'business_date', 'completed_at', 'cash_session_id', 'approved_at', 'approved_by', 'approval_override_id', 'rejected_at', 'rejected_by', 'rejection_reason');
CREATE TRIGGER sales_returns_final BEFORE UPDATE ON sales.sales_returns
    FOR EACH ROW WHEN (OLD.status <> 'PendingApproval') EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sales_returns_no_truncate BEFORE TRUNCATE ON sales.sales_returns
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sales_return_lines_immutable BEFORE UPDATE OR DELETE ON sales.sales_return_lines
    FOR EACH ROW EXECUTE FUNCTION sales.only_these_columns_change('disposition', 'disposition_at', 'disposition_business_date', 'disposition_by', 'disposition_note', 'cost_amount'); -- cost_amount: see sale_line_allocations
CREATE TRIGGER sales_return_lines_final BEFORE UPDATE ON sales.sales_return_lines
    FOR EACH ROW WHEN (OLD.disposition <> 'PendingInspection') EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sales_return_lines_no_truncate BEFORE TRUNCATE ON sales.sales_return_lines
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER refunds_no_update_delete BEFORE UPDATE OR DELETE ON sales.refunds
    FOR EACH ROW EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER refunds_no_truncate BEFORE TRUNCATE ON sales.refunds
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sales_return_print_records_no_update_delete BEFORE UPDATE OR DELETE ON sales.sales_return_print_records
    FOR EACH ROW EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER sales_return_print_records_no_truncate BEFORE TRUNCATE ON sales.sales_return_print_records
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
