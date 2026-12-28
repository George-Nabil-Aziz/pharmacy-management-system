-- Returns to suppliers (US-05-16, US-05-17). The stock of a draft is held in inventory.stock_reservations.
CREATE TABLE procurement.supplier_returns (
    id              uuid          PRIMARY KEY,
    organization_id uuid          NOT NULL,
    branch_id       uuid          NOT NULL,
    supplier_id     uuid          NOT NULL,
    status          varchar(16)   NOT NULL CHECK (status IN ('Draft', 'Posted')),
    number          varchar(40),
    reason_code     varchar(20)   NOT NULL CHECK (reason_code IN ('Expired', 'NearExpiry', 'Damaged', 'Recall', 'Overstock', 'WrongItem', 'Other')),
    notes           varchar(1000),
    total_value     numeric(19,2) NOT NULL CHECK (total_value >= 0), -- sum of the lines: the debit note
    business_date   date,         -- of the posting
    posted_at       timestamptz,
    posted_by       uuid,
    created_at      timestamptz   NOT NULL,
    created_by      uuid          NOT NULL,
    updated_at      timestamptz   NOT NULL,
    updated_by      uuid          NOT NULL,
    edited_by       uuid[]        NOT NULL DEFAULT '{}', -- everybody who saved the draft after it was created: with controlled medicines they may not post it
    CONSTRAINT uq_supplier_returns_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_supplier_returns_number UNIQUE (organization_id, branch_id, number),
    CONSTRAINT ck_supplier_returns_posted CHECK (num_nonnulls(number, business_date, posted_at, posted_by) = CASE status WHEN 'Posted' THEN 4 ELSE 0 END),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, supplier_id) REFERENCES procurement.suppliers (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, posted_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_supplier_returns_list ON procurement.supplier_returns (organization_id, branch_id, business_date DESC);
CREATE INDEX ix_supplier_returns_supplier ON procurement.supplier_returns (organization_id, supplier_id, business_date DESC);

-- One row for each batch: a line of the user that needs several batches is several rows.
CREATE TABLE procurement.supplier_return_lines (
    id                 uuid          PRIMARY KEY,
    organization_id    uuid          NOT NULL,
    supplier_return_id uuid          NOT NULL,
    line_no            integer       NOT NULL,
    medicine_id        uuid          NOT NULL,
    batch_id           uuid          NOT NULL,
    quantity           integer       NOT NULL CHECK (quantity > 0), -- base units
    unit_cost          numeric(19,4) NOT NULL CHECK (unit_cost >= 0), -- of the batch
    line_value         numeric(19,2) NOT NULL,
    selection_mode     varchar(10)   NOT NULL CHECK (selection_mode IN ('Fefo', 'Manual')),
    CONSTRAINT uq_supplier_return_lines_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_supplier_return_lines_no UNIQUE (supplier_return_id, line_no),
    CONSTRAINT uq_supplier_return_lines_batch UNIQUE (supplier_return_id, batch_id),
    CONSTRAINT ck_supplier_return_lines_value CHECK (line_value = round(quantity * unit_cost, 2)),
    FOREIGN KEY (organization_id, supplier_return_id) REFERENCES procurement.supplier_returns (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, batch_id) REFERENCES inventory.batches (organization_id, id)
);
CREATE INDEX ix_supplier_return_lines_medicine ON procurement.supplier_return_lines (organization_id, medicine_id);
