-- Batches, their balances and the movement ledger (SPEC-04 §8.1, ADR-003).
-- Only StockLedger writes batch_balances and stock_movements. All quantities are base units.
CREATE SCHEMA IF NOT EXISTS inventory;

CREATE TABLE inventory.batches (
    id                     uuid          PRIMARY KEY,
    organization_id        uuid          NOT NULL,
    branch_id              uuid          NOT NULL,
    medicine_id            uuid          NOT NULL,
    batch_number           varchar(40)   NOT NULL,
    expiry_date            date          NOT NULL,
    unit_cost              numeric(19,4) NOT NULL CHECK (unit_cost >= 0),
    supplier_id            uuid,          -- no foreign key: suppliers belong to a later module (Procurement)
    selling_price_override numeric(19,4) CHECK (selling_price_override > 0), -- per pack (BR-04-012)
    -- Read by every eligibility check. The quarantine workflow that sets it is US-04-17 (V1).
    quarantined_at         timestamptz,
    quarantine_reason      varchar(500),
    status                 varchar(16)   NOT NULL CHECK (status IN ('Active', 'Depleted', 'Expired', 'Quarantined')),
    created_at             timestamptz   NOT NULL,
    created_by             uuid          NOT NULL,
    CONSTRAINT ux_batches_id UNIQUE (organization_id, id),
    CONSTRAINT ux_batches_scope UNIQUE (organization_id, branch_id, medicine_id, id), -- balances and movements refer to it, so their copies of branch and medicine are always right
    CONSTRAINT ux_batches_receipt_key UNIQUE NULLS NOT DISTINCT (organization_id, branch_id, medicine_id, batch_number, expiry_date, unit_cost, supplier_id),
    CONSTRAINT ck_batches_quarantine_reason CHECK (quarantined_at IS NULL OR quarantine_reason IS NOT NULL),
    CONSTRAINT fk_batches_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    CONSTRAINT fk_batches_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id)
);
CREATE INDEX ix_batches_fefo ON inventory.batches (organization_id, branch_id, medicine_id, expiry_date, created_at, id);
CREATE INDEX ix_batches_expiry ON inventory.batches (organization_id, branch_id, expiry_date); -- batch list, expiry jobs

CREATE TABLE inventory.batch_balances (
    batch_id               uuid        PRIMARY KEY,
    organization_id        uuid        NOT NULL,
    branch_id              uuid        NOT NULL,
    medicine_id            uuid        NOT NULL,
    on_hand                integer     NOT NULL DEFAULT 0,
    reserved               integer     NOT NULL DEFAULT 0, -- always 0 until transfers and supplier returns are built
    last_movement_sequence bigint      NOT NULL DEFAULT 0,
    updated_at             timestamptz NOT NULL,
    -- The last guard against overselling (BR-G-08): the service checks first, under the row lock.
    CONSTRAINT ck_batch_balances_on_hand_nonneg CHECK (on_hand >= 0),
    CONSTRAINT ck_batch_balances_reserved_nonneg CHECK (reserved >= 0),
    CONSTRAINT ck_batch_balances_reserved_le_on_hand CHECK (reserved <= on_hand),
    CONSTRAINT fk_batch_balances_batch FOREIGN KEY (organization_id, branch_id, medicine_id, batch_id) REFERENCES inventory.batches (organization_id, branch_id, medicine_id, id)
);
CREATE INDEX ix_batch_balances_medicine ON inventory.batch_balances (organization_id, medicine_id); -- stock check of the catalog

-- Not partitioned: one pharmacy writes a few hundred thousand rows a year (ASSUMPTIONS-AND-OPEN-DECISIONS §2).
CREATE TABLE inventory.stock_movements (
    id                   uuid          PRIMARY KEY,
    organization_id      uuid          NOT NULL,
    branch_id            uuid          NOT NULL,
    medicine_id          uuid          NOT NULL,
    batch_id             uuid          NOT NULL,
    batch_sequence       bigint        NOT NULL CHECK (batch_sequence > 0),
    type                 varchar(24)   NOT NULL,
    quantity_delta       integer       NOT NULL CHECK (quantity_delta <> 0),
    balance_after        integer       NOT NULL CHECK (balance_after >= 0),
    unit_cost            numeric(19,4) NOT NULL,
    source_document_type varchar(32)   NOT NULL,
    source_document_id   uuid          NOT NULL,
    source_line_id       uuid,
    occurred_at          timestamptz   NOT NULL,
    business_date        date          NOT NULL,
    user_id              uuid          NOT NULL,
    correlation_id       varchar(100)  NOT NULL,
    CONSTRAINT ux_stock_movements_sequence UNIQUE (batch_id, batch_sequence),
    CONSTRAINT fk_stock_movements_batch FOREIGN KEY (organization_id, branch_id, medicine_id, batch_id) REFERENCES inventory.batches (organization_id, branch_id, medicine_id, id)
);
CREATE INDEX ix_stock_movements_medicine ON inventory.stock_movements (organization_id, branch_id, medicine_id, occurred_at DESC, batch_id, batch_sequence DESC); -- stock card
CREATE INDEX ix_stock_movements_document ON inventory.stock_movements (organization_id, source_document_type, source_document_id);

-- The ledger can only grow (BR-G-25); a mistake is corrected by another movement.
CREATE FUNCTION inventory.stock_movements_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'inventory.stock_movements is append-only (% is not allowed)', TG_OP USING ERRCODE = 'restrict_violation';
END;
$$;
CREATE TRIGGER stock_movements_no_update_delete BEFORE UPDATE OR DELETE ON inventory.stock_movements
    FOR EACH ROW EXECUTE FUNCTION inventory.stock_movements_append_only();
CREATE TRIGGER stock_movements_no_truncate BEFORE TRUNCATE ON inventory.stock_movements
    FOR EACH STATEMENT EXECUTE FUNCTION inventory.stock_movements_append_only();
