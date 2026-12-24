-- Goods receipts without a purchase order (US-05-04 … US-05-08). Columns for purchase orders and supplier invoices come
-- with those features.
CREATE TABLE procurement.goods_receipts (
    id                            uuid          PRIMARY KEY,
    organization_id               uuid          NOT NULL,
    branch_id                     uuid          NOT NULL,
    supplier_id                   uuid          NOT NULL,
    status                        varchar(16)   NOT NULL CHECK (status IN ('Draft', 'Posted', 'Reversed')),
    number                        varchar(40),
    supplier_delivery_note_number varchar(50),
    supplier_invoice_reference    varchar(50),
    supplier_delivery_date        date          NOT NULL,
    notes                         varchar(1000),
    total_net_amount              numeric(19,2) NOT NULL CHECK (total_net_amount >= 0), -- sum of the lines
    business_date                 date,         -- of the posting
    posted_at                     timestamptz,
    posted_by                     uuid,
    reversed_at                   timestamptz,
    reversed_by                   uuid,
    reversal_reason               varchar(500),
    created_at                    timestamptz   NOT NULL,
    created_by                    uuid          NOT NULL,
    updated_at                    timestamptz   NOT NULL,
    updated_by                    uuid          NOT NULL,
    CONSTRAINT uq_goods_receipts_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_goods_receipts_number UNIQUE (organization_id, branch_id, number),
    CONSTRAINT ck_goods_receipts_posted CHECK ((status = 'Draft') = (number IS NULL) AND num_nonnulls(number, business_date, posted_at, posted_by) IN (0, 4)),
    CONSTRAINT ck_goods_receipts_reversed CHECK (num_nonnulls(reversed_at, reversed_by, reversal_reason) = CASE status WHEN 'Reversed' THEN 3 ELSE 0 END),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, supplier_id) REFERENCES procurement.suppliers (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, posted_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, reversed_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_goods_receipts_list ON procurement.goods_receipts (organization_id, branch_id, business_date DESC);
CREATE INDEX ix_goods_receipts_supplier ON procurement.goods_receipts (organization_id, supplier_id, business_date DESC);

CREATE TABLE procurement.goods_receipt_lines (
    id                         uuid          PRIMARY KEY,
    organization_id            uuid          NOT NULL,
    goods_receipt_id           uuid          NOT NULL,
    line_no                    smallint      NOT NULL,
    medicine_id                uuid          NOT NULL,
    pack_size                  integer       NOT NULL CHECK (pack_size > 0), -- when the line was saved
    batch_number               varchar(40)   NOT NULL,                       -- as typed; Inventory stores it normalized
    expiry_date                date          NOT NULL,
    manufacture_date           date,
    paid_packs                 integer       NOT NULL CHECK (paid_packs >= 0),
    bonus_packs                integer       NOT NULL CHECK (bonus_packs >= 0),
    unit_cost_per_pack         numeric(19,4) NOT NULL CHECK (unit_cost_per_pack >= 0),
    discount_percent           numeric(5,2)  NOT NULL CHECK (discount_percent BETWEEN 0 AND 100),
    -- Calculated by ReceiptLineAmounts
    gross_amount               numeric(19,2) NOT NULL,
    discount_amount            numeric(19,2) NOT NULL,
    net_amount                 numeric(19,2) NOT NULL,
    received_base_units        integer       NOT NULL,
    effective_unit_cost        numeric(19,4) NOT NULL,
    shelf_life_override_reason varchar(500),  -- typed in the draft; it counts only when the posting needed it
    -- Set by the posting
    batch_id                   uuid,
    remaining_shelf_life_days  integer,
    shelf_life_override_by     uuid,
    CONSTRAINT uq_goods_receipt_lines_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_goods_receipt_lines_no UNIQUE (goods_receipt_id, line_no),
    CONSTRAINT ck_goods_receipt_lines_units CHECK (received_base_units = (paid_packs + bonus_packs) * pack_size AND received_base_units > 0),
    CONSTRAINT ck_goods_receipt_lines_net CHECK (net_amount = gross_amount - discount_amount AND net_amount >= 0),
    FOREIGN KEY (organization_id, goods_receipt_id) REFERENCES procurement.goods_receipts (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, batch_id) REFERENCES inventory.batches (organization_id, id),
    FOREIGN KEY (organization_id, shelf_life_override_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_goods_receipt_lines_medicine ON procurement.goods_receipt_lines (organization_id, medicine_id);
CREATE INDEX ix_goods_receipt_lines_batch ON procurement.goods_receipt_lines (organization_id, batch_id);
