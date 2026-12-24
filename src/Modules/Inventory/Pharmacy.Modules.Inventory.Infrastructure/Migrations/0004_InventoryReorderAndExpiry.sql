-- Reorder levels of a branch (US-04-16). A row that is not active turns the alerts of the medicine off, also the default of the catalog.
CREATE TABLE inventory.reorder_settings (
    organization_id uuid        NOT NULL,
    branch_id       uuid        NOT NULL,
    medicine_id     uuid        NOT NULL,
    min_quantity    integer     NOT NULL CHECK (min_quantity >= 0),
    max_quantity    integer     NOT NULL,
    is_active       boolean     NOT NULL DEFAULT true,
    updated_at      timestamptz NOT NULL,
    updated_by      uuid        NOT NULL,
    PRIMARY KEY (organization_id, branch_id, medicine_id),
    CONSTRAINT ck_reorder_settings_max CHECK (max_quantity > min_quantity),
    CONSTRAINT fk_reorder_settings_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    CONSTRAINT fk_reorder_settings_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id)
);

-- The medicines that were low when the job looked last. A new row is the moment to notify; the row goes when the stock is back.
CREATE TABLE inventory.low_stock (
    organization_id uuid        NOT NULL,
    branch_id       uuid        NOT NULL,
    medicine_id     uuid        NOT NULL,
    since           timestamptz NOT NULL,
    PRIMARY KEY (organization_id, branch_id, medicine_id),
    CONSTRAINT fk_low_stock_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    CONSTRAINT fk_low_stock_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id)
);

-- The business date on which the batch was part of a notification; null: not reported yet (US-04-15).
ALTER TABLE inventory.batches ADD COLUMN near_expiry_reported_on date, ADD COLUMN expired_reported_on date;

-- One notification of each type per branch and business date (FR-10-026); the key decides when two runs overlap.
CREATE TABLE inventory.expiry_notices (
    organization_id uuid        NOT NULL,
    branch_id       uuid        NOT NULL,
    type            varchar(60) NOT NULL,
    business_date   date        NOT NULL,
    PRIMARY KEY (organization_id, branch_id, type, business_date),
    CONSTRAINT fk_expiry_notices_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
