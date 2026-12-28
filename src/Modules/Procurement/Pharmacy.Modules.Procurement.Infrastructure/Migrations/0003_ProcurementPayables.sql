-- What the pharmacy owes its suppliers (US-05-13 … US-05-21): the ledger and the supplier invoices. Purchase orders, supplier
-- returns and payments bring their own tables.
CREATE TABLE procurement.supplier_ledger_entries (
    id                   uuid          PRIMARY KEY,
    organization_id      uuid          NOT NULL,
    branch_id            uuid          NOT NULL,
    supplier_id          uuid          NOT NULL,
    seq                  bigint        GENERATED ALWAYS AS IDENTITY, -- order of recording
    entry_type           varchar(20)   NOT NULL CHECK (entry_type IN ('OpeningBalance', 'Invoice', 'InvoiceCancellation', 'Payment', 'PaymentReversal', 'DebitNote')),
    debit                numeric(19,2) NOT NULL CHECK (debit >= 0),  -- the pharmacy owes less
    credit               numeric(19,2) NOT NULL CHECK (credit >= 0), -- the pharmacy owes more
    source_document_type varchar(30),
    source_document_id   uuid,
    document_number      varchar(100),  -- or the typed reference of an opening balance
    business_date        date          NOT NULL,
    occurred_at          timestamptz   NOT NULL,
    user_id              uuid          NOT NULL,
    CONSTRAINT uq_supplier_ledger_entries_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_supplier_ledger_entries_side CHECK ((debit = 0) <> (credit = 0) OR entry_type <> 'OpeningBalance' AND debit = 0 AND credit = 0),
    CONSTRAINT ck_supplier_ledger_entries_type CHECK (CASE entry_type WHEN 'OpeningBalance' THEN true WHEN 'Invoice' THEN debit = 0 WHEN 'PaymentReversal' THEN debit = 0 ELSE credit = 0 END),
    CONSTRAINT ck_supplier_ledger_entries_source CHECK ((entry_type = 'OpeningBalance') = (source_document_id IS NULL) AND (source_document_id IS NULL) = (source_document_type IS NULL)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, supplier_id) REFERENCES procurement.suppliers (organization_id, id),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_supplier_ledger_entries_statement ON procurement.supplier_ledger_entries (organization_id, supplier_id, branch_id, business_date, seq);
CREATE UNIQUE INDEX uq_supplier_ledger_entries_opening ON procurement.supplier_ledger_entries (organization_id, supplier_id, branch_id) WHERE entry_type = 'OpeningBalance';
-- One document posts one entry of a type, whatever goes wrong above it.
CREATE UNIQUE INDEX uq_supplier_ledger_entries_document ON procurement.supplier_ledger_entries (organization_id, source_document_id, entry_type) WHERE source_document_id IS NOT NULL;

CREATE FUNCTION procurement.refuse_ledger_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'procurement.% is append-only', TG_TABLE_NAME;
END $$;
CREATE TRIGGER supplier_ledger_entries_append_only BEFORE UPDATE OR DELETE ON procurement.supplier_ledger_entries
    FOR EACH ROW EXECUTE FUNCTION procurement.refuse_ledger_change();

CREATE TABLE procurement.supplier_invoices (
    id                      uuid          PRIMARY KEY,
    organization_id         uuid          NOT NULL,
    branch_id               uuid          NOT NULL,
    supplier_id             uuid          NOT NULL,
    status                  varchar(16)   NOT NULL CHECK (status IN ('Draft', 'Posted', 'PartiallyPaid', 'Paid', 'Cancelled')),
    number                  varchar(40),
    supplier_invoice_number varchar(50)   NOT NULL,
    invoice_date            date          NOT NULL,
    due_date                date          NOT NULL,
    supplier_stated_total   numeric(19,2) NOT NULL CHECK (supplier_stated_total >= 0),
    header_discount_amount  numeric(19,2) NOT NULL DEFAULT 0 CHECK (header_discount_amount >= 0),
    subtotal_net            numeric(19,2) NOT NULL CHECK (subtotal_net >= 0), -- sum of the lines, before the header discount
    tax_amount              numeric(19,2) NOT NULL CHECK (tax_amount >= 0),
    total_amount            numeric(19,2) NOT NULL,
    paid_amount             numeric(19,2) NOT NULL DEFAULT 0,                 -- sum of the active payment allocations
    outstanding_amount      numeric(19,2) NOT NULL GENERATED ALWAYS AS (CASE WHEN status IN ('Draft', 'Cancelled') THEN 0 ELSE total_amount - paid_amount END) STORED,
    notes                   varchar(1000),
    has_variance            boolean       NOT NULL DEFAULT false,
    variance_reason         varchar(500),
    variance_approved_by    uuid,
    business_date           date,         -- of the posting
    posted_at               timestamptz,
    posted_by               uuid,
    cancelled_at            timestamptz,
    cancelled_by            uuid,
    cancellation_reason     varchar(500),
    created_at              timestamptz   NOT NULL,
    created_by              uuid          NOT NULL,
    updated_at              timestamptz   NOT NULL,
    updated_by              uuid          NOT NULL,
    CONSTRAINT uq_supplier_invoices_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_supplier_invoices_number UNIQUE (organization_id, branch_id, number),
    CONSTRAINT ck_supplier_invoices_dates CHECK (due_date >= invoice_date),
    CONSTRAINT ck_supplier_invoices_total CHECK (header_discount_amount <= subtotal_net AND total_amount = subtotal_net - header_discount_amount + tax_amount),
    CONSTRAINT ck_supplier_invoices_paid CHECK (paid_amount BETWEEN 0 AND total_amount
        AND CASE status WHEN 'PartiallyPaid' THEN paid_amount > 0 AND paid_amount < total_amount WHEN 'Paid' THEN paid_amount = total_amount ELSE paid_amount = 0 END),
    CONSTRAINT ck_supplier_invoices_posted CHECK (num_nonnulls(number, business_date, posted_at, posted_by) = CASE WHEN status = 'Draft' THEN 0 WHEN status = 'Cancelled' AND number IS NULL THEN 0 ELSE 4 END),
    CONSTRAINT ck_supplier_invoices_cancelled CHECK (num_nonnulls(cancelled_at, cancelled_by, cancellation_reason) = CASE status WHEN 'Cancelled' THEN 3 ELSE 0 END),
    CONSTRAINT ck_supplier_invoices_variance CHECK ((variance_reason IS NULL) = (variance_approved_by IS NULL)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, supplier_id) REFERENCES procurement.suppliers (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, posted_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, cancelled_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, variance_approved_by) REFERENCES identity.users (organization_id, id)
);
CREATE UNIQUE INDEX uq_supplier_invoices_supplier_number ON procurement.supplier_invoices (organization_id, supplier_id, upper(supplier_invoice_number)) WHERE status <> 'Cancelled';
CREATE INDEX ix_supplier_invoices_list ON procurement.supplier_invoices (organization_id, branch_id, invoice_date DESC);
CREATE INDEX ix_supplier_invoices_open ON procurement.supplier_invoices (organization_id, branch_id, supplier_id, due_date) WHERE status IN ('Posted', 'PartiallyPaid');

CREATE TABLE procurement.supplier_invoice_lines (
    id                         uuid          PRIMARY KEY,
    organization_id            uuid          NOT NULL,
    supplier_invoice_id        uuid          NOT NULL,
    line_no                    smallint      NOT NULL,
    goods_receipt_line_id      uuid          NOT NULL,
    medicine_id                uuid          NOT NULL,
    invoiced_packs             integer       NOT NULL CHECK (invoiced_packs > 0),
    unit_cost_per_pack         numeric(19,4) NOT NULL CHECK (unit_cost_per_pack >= 0),
    discount_percent           numeric(5,2)  NOT NULL CHECK (discount_percent BETWEEN 0 AND 100),
    net_amount                 numeric(19,2) NOT NULL CHECK (net_amount >= 0),
    tax_category_id            uuid          NOT NULL,
    tax_rate                   numeric(5,2)  NOT NULL CHECK (tax_rate BETWEEN 0 AND 100),
    tax_amount                 numeric(19,2) NOT NULL CHECK (tax_amount >= 0),
    receipt_unit_cost_per_pack numeric(19,4) NOT NULL,
    po_unit_cost_per_pack      numeric(19,4), -- null without a purchase order
    price_variance_percent     numeric(9,2),  -- the larger of both comparisons; null when it cannot be calculated
    is_flagged                 boolean       NOT NULL DEFAULT false,
    CONSTRAINT uq_supplier_invoice_lines_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_supplier_invoice_lines_no UNIQUE (supplier_invoice_id, line_no),
    CONSTRAINT uq_supplier_invoice_lines_receipt_line UNIQUE (supplier_invoice_id, goods_receipt_line_id),
    FOREIGN KEY (organization_id, supplier_invoice_id) REFERENCES procurement.supplier_invoices (organization_id, id),
    FOREIGN KEY (organization_id, goods_receipt_line_id) REFERENCES procurement.goods_receipt_lines (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id)
);
CREATE INDEX ix_supplier_invoice_lines_receipt_line ON procurement.supplier_invoice_lines (organization_id, goods_receipt_line_id);

-- Paid packs that posted invoices already contain (FR-05-038).
ALTER TABLE procurement.goods_receipt_lines ADD COLUMN invoiced_paid_packs integer NOT NULL DEFAULT 0;
ALTER TABLE procurement.goods_receipt_lines ADD CONSTRAINT ck_goods_receipt_lines_invoiced CHECK (invoiced_paid_packs BETWEEN 0 AND paid_packs);
