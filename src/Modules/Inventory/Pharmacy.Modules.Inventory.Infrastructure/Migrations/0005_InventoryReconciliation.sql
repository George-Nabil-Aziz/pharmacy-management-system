-- Nightly comparison of balances and ledger (US-04-18). It reports and never corrects (BR-04-028).
CREATE TABLE inventory.reconciliation_runs (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL REFERENCES org.organizations (id),
    business_date   date        NOT NULL,
    run_at          timestamptz NOT NULL,
    requested_by    uuid,       -- null: the nightly job
    batches_checked integer     NOT NULL,
    open_findings   integer     NOT NULL,
    new_findings    integer     NOT NULL,
    CONSTRAINT ux_reconciliation_runs_id UNIQUE (organization_id, id)
);
CREATE UNIQUE INDEX ux_reconciliation_runs_nightly ON inventory.reconciliation_runs (organization_id, business_date) WHERE requested_by IS NULL;
CREATE INDEX ix_reconciliation_runs_time ON inventory.reconciliation_runs (organization_id, run_at DESC);

-- One row for as long as the same problem lasts.
CREATE TABLE inventory.reconciliation_findings (
    id                uuid        PRIMARY KEY,
    organization_id   uuid        NOT NULL,
    branch_id         uuid        NOT NULL,
    batch_id          uuid        NOT NULL,
    check_code        varchar(20) NOT NULL CHECK (check_code IN ('ON_HAND_SUM', 'BALANCE_AFTER', 'SEQUENCE_GAP', 'RESERVED_SUM', 'STATUS_DERIVATION')),
    expected_value    varchar(20) NOT NULL,
    actual_value      varchar(20) NOT NULL,
    first_run_id      uuid        NOT NULL,
    first_detected_at timestamptz NOT NULL,
    last_detected_at  timestamptz NOT NULL,
    resolved_at       timestamptz, -- when a later run no longer found it
    CONSTRAINT fk_reconciliation_findings_run FOREIGN KEY (organization_id, first_run_id) REFERENCES inventory.reconciliation_runs (organization_id, id),
    CONSTRAINT fk_reconciliation_findings_batch FOREIGN KEY (organization_id, batch_id) REFERENCES inventory.batches (organization_id, id)
);
CREATE UNIQUE INDEX ux_reconciliation_findings_open ON inventory.reconciliation_findings (batch_id, check_code) WHERE resolved_at IS NULL;

-- Stock and value of each medicine at the end of a business date (US-04-26). Only medicines with stock have a row.
CREATE TABLE inventory.valuation_snapshots (
    organization_id   uuid          NOT NULL,
    branch_id         uuid          NOT NULL,
    business_date     date          NOT NULL,
    medicine_id       uuid          NOT NULL,
    sellable_qty      integer       NOT NULL,
    sellable_value    numeric(19,2) NOT NULL,
    near_expiry_qty   integer       NOT NULL,
    near_expiry_value numeric(19,2) NOT NULL,
    expired_qty       integer       NOT NULL,
    expired_value     numeric(19,2) NOT NULL,
    quarantined_qty   integer       NOT NULL,
    quarantined_value numeric(19,2) NOT NULL,
    PRIMARY KEY (organization_id, branch_id, business_date, medicine_id),
    CONSTRAINT fk_valuation_snapshots_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    CONSTRAINT fk_valuation_snapshots_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id)
);
CREATE INDEX ix_stock_movements_date ON inventory.stock_movements (organization_id, branch_id, business_date); -- valuation of a day
