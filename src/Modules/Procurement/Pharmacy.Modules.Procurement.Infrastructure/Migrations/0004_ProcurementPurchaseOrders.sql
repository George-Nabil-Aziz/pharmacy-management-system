-- Purchase orders, and goods receipts against them (US-05-09 … US-05-12).
CREATE TABLE procurement.purchase_orders (
    id                           uuid          PRIMARY KEY,
    organization_id              uuid          NOT NULL,
    branch_id                    uuid          NOT NULL,
    supplier_id                  uuid          NOT NULL,
    status                       varchar(20)   NOT NULL CHECK (status IN ('Draft', 'Submitted', 'Approved', 'PartiallyReceived', 'Received', 'Closed', 'Cancelled')),
    number                       varchar(40)   NOT NULL, -- given when the draft is created
    expected_delivery_date       date,
    notes                        varchar(1000),
    total_amount                 numeric(19,2) NOT NULL CHECK (total_amount >= 0), -- sum of the lines
    submitted_at                 timestamptz,
    submitted_by                 uuid,
    credit_limit_acknowledged_by uuid,         -- submitted although it exceeds the credit limit of the supplier
    approval_mode                varchar(16)   CHECK (approval_mode IN ('Manual', 'BelowThreshold')),
    approved_at                  timestamptz,
    approved_by                  uuid,         -- null when the order was below the threshold
    rejected_at                  timestamptz,  -- the last rejection of a draft; the next submission clears it
    rejected_by                  uuid,
    rejection_reason             varchar(500),
    cancelled_at                 timestamptz,
    cancelled_by                 uuid,
    cancellation_reason          varchar(500),
    closed_at                    timestamptz,
    closed_by                    uuid,
    close_reason                 varchar(500), -- required when packs are missing
    edited_by                    uuid[]        NOT NULL DEFAULT '{}', -- everyone who changed the draft after its creation
    created_at                   timestamptz   NOT NULL,
    created_by                   uuid          NOT NULL,
    updated_at                   timestamptz   NOT NULL,
    updated_by                   uuid          NOT NULL,
    CONSTRAINT uq_purchase_orders_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_purchase_orders_supplier UNIQUE (organization_id, branch_id, supplier_id, id),
    CONSTRAINT uq_purchase_orders_number UNIQUE (organization_id, branch_id, number),
    CONSTRAINT ck_purchase_orders_submitted CHECK (num_nonnulls(submitted_at, submitted_by) = CASE status WHEN 'Draft' THEN 0 WHEN 'Cancelled' THEN num_nonnulls(submitted_at) * 2 ELSE 2 END),
    CONSTRAINT ck_purchase_orders_approved CHECK (CASE WHEN status IN ('Draft', 'Submitted') THEN approval_mode IS NULL WHEN status = 'Cancelled' THEN true ELSE approval_mode IS NOT NULL END
        AND (approval_mode IS NULL) = (approved_at IS NULL) AND (approval_mode IS NOT DISTINCT FROM 'Manual') = (approved_by IS NOT NULL)),
    CONSTRAINT ck_purchase_orders_approver CHECK (approved_by IS NULL OR approved_by NOT IN (created_by, submitted_by) AND approved_by <> ALL (edited_by)),
    CONSTRAINT ck_purchase_orders_rejected CHECK (num_nonnulls(rejected_at, rejected_by, rejection_reason) IN (0, 3)),
    CONSTRAINT ck_purchase_orders_cancelled CHECK (num_nonnulls(cancelled_at, cancelled_by, cancellation_reason) = CASE status WHEN 'Cancelled' THEN 3 ELSE 0 END),
    CONSTRAINT ck_purchase_orders_closed CHECK (num_nonnulls(closed_at, closed_by) = CASE status WHEN 'Closed' THEN 2 ELSE 0 END AND (close_reason IS NULL OR status = 'Closed')),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, supplier_id) REFERENCES procurement.suppliers (organization_id, id),
    FOREIGN KEY (organization_id, submitted_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, credit_limit_acknowledged_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, approved_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, rejected_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, cancelled_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, closed_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_purchase_orders_list ON procurement.purchase_orders (organization_id, branch_id, created_at DESC);
CREATE INDEX ix_purchase_orders_open ON procurement.purchase_orders (organization_id, supplier_id) WHERE status IN ('Approved', 'PartiallyReceived');

CREATE TABLE procurement.purchase_order_lines (
    id                          uuid          PRIMARY KEY,
    organization_id             uuid          NOT NULL,
    purchase_order_id           uuid          NOT NULL,
    line_no                     smallint      NOT NULL,
    medicine_id                 uuid          NOT NULL,
    pack_size                   integer       NOT NULL CHECK (pack_size > 0), -- when the line was saved
    ordered_packs               integer       NOT NULL CHECK (ordered_packs > 0),
    expected_bonus_packs        integer       NOT NULL CHECK (expected_bonus_packs >= 0),
    expected_unit_cost_per_pack numeric(19,4) NOT NULL CHECK (expected_unit_cost_per_pack > 0),
    line_amount                 numeric(19,2) NOT NULL,
    received_paid_packs         integer       NOT NULL DEFAULT 0 CHECK (received_paid_packs >= 0), -- of the receipts that are posted now
    received_bonus_packs        integer       NOT NULL DEFAULT 0 CHECK (received_bonus_packs >= 0),
    CONSTRAINT uq_purchase_order_lines_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_purchase_order_lines_no UNIQUE (purchase_order_id, line_no),
    CONSTRAINT uq_purchase_order_lines_medicine UNIQUE (purchase_order_id, medicine_id),
    CONSTRAINT uq_purchase_order_lines_id_medicine UNIQUE (organization_id, id, medicine_id),
    FOREIGN KEY (organization_id, purchase_order_id) REFERENCES procurement.purchase_orders (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id)
);
CREATE INDEX ix_purchase_order_lines_medicine ON procurement.purchase_order_lines (organization_id, medicine_id);

-- Null for a receipt without an order. The keys also make sure that branch, supplier and medicine are those of the order.
ALTER TABLE procurement.goods_receipts ADD COLUMN purchase_order_id uuid,
    ADD CONSTRAINT fk_goods_receipts_purchase_order FOREIGN KEY (organization_id, branch_id, supplier_id, purchase_order_id) REFERENCES procurement.purchase_orders (organization_id, branch_id, supplier_id, id);
CREATE INDEX ix_goods_receipts_purchase_order ON procurement.goods_receipts (organization_id, purchase_order_id) WHERE purchase_order_id IS NOT NULL;
ALTER TABLE procurement.goods_receipt_lines ADD COLUMN purchase_order_line_id uuid,
    ADD CONSTRAINT fk_goods_receipt_lines_purchase_order_line FOREIGN KEY (organization_id, purchase_order_line_id, medicine_id) REFERENCES procurement.purchase_order_lines (organization_id, id, medicine_id);
CREATE INDEX ix_goods_receipt_lines_purchase_order_line ON procurement.goods_receipt_lines (organization_id, purchase_order_line_id) WHERE purchase_order_line_id IS NOT NULL;
