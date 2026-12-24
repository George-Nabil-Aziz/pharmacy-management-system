-- Documents that change stock inside this module: adjustments, write-offs and opening balances. They share their life cycle
-- (draft, approval, posting), so they share one table. The types are the source document types of the movements.
CREATE TABLE inventory.stock_documents (
    id               uuid          PRIMARY KEY,
    organization_id  uuid          NOT NULL,
    branch_id        uuid          NOT NULL,
    type             varchar(16)   NOT NULL CHECK (type IN ('StockAdjustment', 'WriteOff', 'OpeningBalance')),
    write_off_type   varchar(8)    CHECK (write_off_type IN ('Damaged', 'Expired')),
    number           varchar(40),  -- given when the draft is submitted or posted; kept when it is rejected (BR-04-030)
    status           varchar(16)   NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'PendingApproval', 'Posted', 'Rejected')),
    note             varchar(1000),
    value_amount     numeric(19,2) NOT NULL DEFAULT 0, -- sum of quantity x unit cost, fixed when it is submitted (BR-04-013)
    created_at       timestamptz   NOT NULL,
    created_by       uuid          NOT NULL,
    submitted_at     timestamptz,
    submitted_by     uuid,
    approved_at      timestamptz,
    approved_by      uuid,
    rejected_at      timestamptz,
    rejected_by      uuid,
    rejection_reason varchar(500),
    CONSTRAINT ux_stock_documents_id UNIQUE (organization_id, id),
    CONSTRAINT ux_stock_documents_number UNIQUE (organization_id, branch_id, number),
    CONSTRAINT ck_stock_documents_write_off_type CHECK ((type = 'WriteOff') = (write_off_type IS NOT NULL)),
    CONSTRAINT ck_stock_documents_number CHECK ((status = 'Draft') = (number IS NULL)),
    CONSTRAINT ck_stock_documents_approver CHECK (approved_by IS NULL OR approved_by NOT IN (submitted_by, created_by)), -- BR-G-28
    CONSTRAINT fk_stock_documents_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
CREATE INDEX ix_stock_documents_list ON inventory.stock_documents (organization_id, branch_id, type, created_at DESC, id DESC);

CREATE TABLE inventory.stock_document_lines (
    id                     uuid          PRIMARY KEY,
    organization_id        uuid          NOT NULL,
    document_id            uuid          NOT NULL,
    line_no                integer       NOT NULL,
    medicine_id            uuid          NOT NULL,
    direction              varchar(10)   NOT NULL CHECK (direction IN ('Increase', 'Decrease', 'Reclassify')),
    batch_id               uuid,         -- the batch that loses or gets stock; null when the line describes a batch to find or create
    batch_number           varchar(40),
    expiry_date            date,
    unit_cost              numeric(19,4) CHECK (unit_cost >= 0),
    selling_price_override numeric(19,4) CHECK (selling_price_override > 0),
    pack_size              integer       NOT NULL, -- the one the quantity was entered with
    quantity               integer       NOT NULL CHECK (quantity > 0),
    reason_code            varchar(20),
    note                   varchar(500),
    CONSTRAINT ux_stock_document_lines_no UNIQUE (document_id, line_no),
    CONSTRAINT ck_stock_document_lines_batch CHECK (batch_id IS NOT NULL OR (batch_number IS NOT NULL AND expiry_date IS NOT NULL AND unit_cost IS NOT NULL)),
    CONSTRAINT fk_stock_document_lines_document FOREIGN KEY (organization_id, document_id) REFERENCES inventory.stock_documents (organization_id, id),
    CONSTRAINT fk_stock_document_lines_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    CONSTRAINT fk_stock_document_lines_batch FOREIGN KEY (organization_id, batch_id) REFERENCES inventory.batches (organization_id, id)
);

-- A row says that the opening balances of the branch are finished. It is never removed (OD-04-04).
CREATE TABLE inventory.opening_balance_locks (
    organization_id uuid        NOT NULL,
    branch_id       uuid        NOT NULL,
    locked_at       timestamptz NOT NULL,
    locked_by       uuid        NOT NULL,
    PRIMARY KEY (organization_id, branch_id),
    CONSTRAINT fk_opening_balance_locks_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
