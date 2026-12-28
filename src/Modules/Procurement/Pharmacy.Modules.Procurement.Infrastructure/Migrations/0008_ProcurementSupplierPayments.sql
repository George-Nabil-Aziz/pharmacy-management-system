-- Payments to suppliers and the invoices they pay (US-05-18, US-05-19).
CREATE TABLE procurement.supplier_payments (
    id                 uuid          PRIMARY KEY,
    organization_id    uuid          NOT NULL,
    branch_id          uuid          NOT NULL,
    supplier_id        uuid          NOT NULL,
    number             varchar(40)   NOT NULL,
    payment_date       date          NOT NULL, -- the business date of the ledger entry
    method             varchar(16)   NOT NULL CHECK (method IN ('Cash', 'BankTransfer', 'Cheque')),
    amount             numeric(19,2) NOT NULL CHECK (amount > 0),
    allocated_amount   numeric(19,2) NOT NULL DEFAULT 0, -- sum of the allocations
    unallocated_amount numeric(19,2) NOT NULL GENERATED ALWAYS AS (CASE WHEN reversed_at IS NULL THEN amount - allocated_amount ELSE 0 END) STORED,
    bank_reference     varchar(100),
    cheque_number      varchar(30),
    cheque_bank_name   varchar(100),
    cheque_due_date    date,
    notes              varchar(1000),
    recorded_at        timestamptz   NOT NULL,
    recorded_by        uuid          NOT NULL,
    recorded_by_name   varchar(200)  NOT NULL, -- as it was then, for the voucher
    reversed_at        timestamptz,
    reversed_by        uuid,
    reversed_by_name   varchar(200),
    reversal_reason    varchar(500),
    CONSTRAINT uq_supplier_payments_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_supplier_payments_number UNIQUE (organization_id, branch_id, number),
    CONSTRAINT ck_supplier_payments_allocated CHECK (allocated_amount BETWEEN 0 AND amount AND (reversed_at IS NULL OR allocated_amount = 0)),
    CONSTRAINT ck_supplier_payments_details CHECK ((bank_reference IS NOT NULL) = (method = 'BankTransfer')
        AND num_nonnulls(cheque_number, cheque_bank_name, cheque_due_date) = CASE method WHEN 'Cheque' THEN 3 ELSE 0 END),
    CONSTRAINT ck_supplier_payments_reversal CHECK (num_nonnulls(reversed_at, reversed_by, reversed_by_name, reversal_reason) IN (0, 4)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, supplier_id) REFERENCES procurement.suppliers (organization_id, id),
    FOREIGN KEY (organization_id, recorded_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, reversed_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_supplier_payments_list ON procurement.supplier_payments (organization_id, branch_id, payment_date DESC);
CREATE INDEX ix_supplier_payments_supplier ON procurement.supplier_payments (organization_id, supplier_id, branch_id);

-- Only the allocated amount changes, and a payment is reversed once.
CREATE FUNCTION procurement.refuse_payment_change() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' OR OLD.reversed_at IS NOT NULL
        OR (to_jsonb(NEW) - ARRAY['allocated_amount', 'unallocated_amount', 'reversed_at', 'reversed_by', 'reversed_by_name', 'reversal_reason'])
            <> (to_jsonb(OLD) - ARRAY['allocated_amount', 'unallocated_amount', 'reversed_at', 'reversed_by', 'reversed_by_name', 'reversal_reason']) THEN
        RAISE EXCEPTION 'a supplier payment cannot be changed';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER supplier_payments_immutable BEFORE UPDATE OR DELETE ON procurement.supplier_payments
    FOR EACH ROW EXECUTE FUNCTION procurement.refuse_payment_change();

CREATE TABLE procurement.supplier_payment_allocations (
    id                  uuid          PRIMARY KEY,
    organization_id     uuid          NOT NULL,
    supplier_payment_id uuid          NOT NULL,
    supplier_invoice_id uuid          NOT NULL,
    seq                 bigint        GENERATED ALWAYS AS IDENTITY, -- order of recording
    amount              numeric(19,2) NOT NULL CHECK (amount <> 0), -- negative: takes back what a reversed payment had paid
    business_date       date          NOT NULL, -- counts from this date on in reports of the past
    created_at          timestamptz   NOT NULL,
    created_by          uuid          NOT NULL,
    CONSTRAINT uq_supplier_payment_allocations_org_id UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, supplier_payment_id) REFERENCES procurement.supplier_payments (organization_id, id),
    FOREIGN KEY (organization_id, supplier_invoice_id) REFERENCES procurement.supplier_invoices (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_supplier_payment_allocations_payment ON procurement.supplier_payment_allocations (organization_id, supplier_payment_id);
CREATE INDEX ix_supplier_payment_allocations_invoice ON procurement.supplier_payment_allocations (organization_id, supplier_invoice_id);
CREATE TRIGGER supplier_payment_allocations_append_only BEFORE UPDATE OR DELETE ON procurement.supplier_payment_allocations
    FOR EACH ROW EXECUTE FUNCTION procurement.refuse_ledger_change();
