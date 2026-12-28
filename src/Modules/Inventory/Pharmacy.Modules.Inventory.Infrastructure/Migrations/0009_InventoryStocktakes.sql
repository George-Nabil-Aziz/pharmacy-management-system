-- Counting the shelves while the pharmacy sells (SPEC-04 §8.3, US-04-23 to US-04-25).
CREATE TABLE inventory.stocktakes (
    id              uuid          PRIMARY KEY,
    organization_id uuid          NOT NULL,
    branch_id       uuid          NOT NULL,
    type            varchar(8)    NOT NULL CHECK (type IN ('Full', 'Cycle')),
    number          varchar(40),  -- given by the start and kept when it is cancelled later
    status          varchar(16)   NOT NULL DEFAULT 'Draft' CHECK (status IN ('Draft', 'Counting', 'PendingApproval', 'Posted', 'Cancelled')),
    note            varchar(1000),
    round           integer       NOT NULL DEFAULT 1, -- one more each time the approver returns lines
    recount_reason  varchar(500), -- of the last return
    created_at      timestamptz   NOT NULL,
    created_by      uuid          NOT NULL,
    started_at      timestamptz,
    started_by      uuid,
    submitted_at    timestamptz,
    submitted_by    uuid,
    approved_at     timestamptz,
    approved_by     uuid,
    cancelled_at    timestamptz,
    cancelled_by    uuid,
    cancel_reason   varchar(500),
    CONSTRAINT ux_stocktakes_id UNIQUE (organization_id, id),
    CONSTRAINT ux_stocktakes_number UNIQUE (organization_id, branch_id, number),
    CONSTRAINT ck_stocktakes_number CHECK ((started_at IS NULL) = (number IS NULL)),
    CONSTRAINT ck_stocktakes_approver CHECK (approved_by IS NULL OR approved_by <> submitted_by), -- BR-G-28
    CONSTRAINT fk_stocktakes_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
CREATE INDEX ix_stocktakes_list ON inventory.stocktakes (organization_id, branch_id, created_at DESC, id DESC);

-- What a cycle count covers: medicines, and categories with their subcategories. A full count has no rows.
CREATE TABLE inventory.stocktake_scopes (
    organization_id uuid NOT NULL,
    stocktake_id    uuid NOT NULL,
    medicine_id     uuid,
    category_id     uuid,
    CONSTRAINT ux_stocktake_scopes UNIQUE NULLS NOT DISTINCT (stocktake_id, medicine_id, category_id),
    CONSTRAINT ck_stocktake_scopes_kind CHECK ((medicine_id IS NULL) <> (category_id IS NULL)),
    CONSTRAINT fk_stocktake_scopes_stocktake FOREIGN KEY (organization_id, stocktake_id) REFERENCES inventory.stocktakes (organization_id, id),
    CONSTRAINT fk_stocktake_scopes_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    CONSTRAINT fk_stocktake_scopes_category FOREIGN KEY (organization_id, category_id) REFERENCES catalog.medicine_categories (organization_id, id)
);

CREATE TABLE inventory.stocktake_lines (
    id                uuid        PRIMARY KEY,
    organization_id   uuid        NOT NULL,
    branch_id         uuid        NOT NULL,
    stocktake_id      uuid        NOT NULL,
    line_no           integer     NOT NULL,
    medicine_id       uuid        NOT NULL,
    batch_id          uuid,       -- null while the batch that was found is unknown to the system
    is_found          boolean     NOT NULL DEFAULT false, -- added by a counter
    batch_number      varchar(40), -- these three describe a found batch as it was typed
    expiry_date       date,
    unit_cost         numeric(19,4) CHECK (unit_cost >= 0),
    pack_size         integer     NOT NULL, -- the one the units were counted with
    snapshot_on_hand  integer     NOT NULL,
    snapshot_sequence bigint      NOT NULL,
    snapshot_at       timestamptz NOT NULL,
    counted_quantity  integer     CHECK (counted_quantity >= 0),
    counted_at        timestamptz,
    counted_by        uuid,
    exclude_reason    varchar(24) CHECK (exclude_reason IN ('NotAccessible', 'CountedInOtherStocktake', 'Other')),
    exclude_note      varchar(500),
    round             integer     NOT NULL DEFAULT 1, -- the line can be changed only in this round of the stocktake
    edited_by         uuid[]      NOT NULL DEFAULT '{}', -- everybody who counted or excluded it: they may not approve
    expected          integer,    -- these three are fixed by the approval; before it they are calculated when they are read
    variance          integer,
    variance_value    numeric(19,2),
    in_progress       boolean     NOT NULL DEFAULT true, -- false when the stocktake is posted or cancelled
    CONSTRAINT ux_stocktake_lines_no UNIQUE (stocktake_id, line_no),
    CONSTRAINT ck_stocktake_lines_batch CHECK (batch_id IS NOT NULL OR (is_found AND batch_number IS NOT NULL AND expiry_date IS NOT NULL)),
    CONSTRAINT ck_stocktake_lines_count CHECK ((counted_quantity IS NULL) = (counted_at IS NULL) AND (counted_quantity IS NULL) = (counted_by IS NULL)),
    CONSTRAINT ck_stocktake_lines_excluded CHECK (exclude_reason IS NULL OR counted_quantity IS NULL),
    CONSTRAINT fk_stocktake_lines_stocktake FOREIGN KEY (organization_id, stocktake_id) REFERENCES inventory.stocktakes (organization_id, id),
    CONSTRAINT fk_stocktake_lines_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    CONSTRAINT fk_stocktake_lines_batch FOREIGN KEY (organization_id, branch_id, medicine_id, batch_id) REFERENCES inventory.batches (organization_id, branch_id, medicine_id, id)
);
-- BR-04-022: a batch is in at most one open stocktake, also when two of them start at the same moment.
CREATE UNIQUE INDEX ux_stocktake_lines_open_batch ON inventory.stocktake_lines (batch_id) WHERE in_progress;
-- One line for a batch that the system does not know.
CREATE UNIQUE INDEX ux_stocktake_lines_found ON inventory.stocktake_lines (stocktake_id, medicine_id, batch_number) WHERE batch_id IS NULL;
CREATE INDEX ix_stocktake_lines_medicine ON inventory.stocktake_lines (stocktake_id, medicine_id);
