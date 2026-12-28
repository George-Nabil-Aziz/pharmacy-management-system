-- Which document holds which reserved stock (US-05-16). batch_balances.reserved is the sum of the rows of a batch; both change
-- in one transaction under the lock of the balance, and the reconciliation compares them (RESERVED_SUM).
CREATE TABLE inventory.stock_reservations (
    organization_id uuid        NOT NULL,
    branch_id       uuid        NOT NULL,
    medicine_id     uuid        NOT NULL,
    batch_id        uuid        NOT NULL,
    document_type   varchar(32) NOT NULL CHECK (document_type IN ('SupplierReturn')),
    document_id     uuid        NOT NULL, -- no foreign key: the documents belong to a later module (Procurement)
    quantity        integer     NOT NULL CHECK (quantity > 0),
    is_manual       boolean     NOT NULL, -- the user picked this batch against the first-expired rule
    PRIMARY KEY (document_id, batch_id),
    CONSTRAINT fk_stock_reservations_batch FOREIGN KEY (organization_id, branch_id, medicine_id, batch_id) REFERENCES inventory.batches (organization_id, branch_id, medicine_id, id)
);
CREATE INDEX ix_stock_reservations_batch ON inventory.stock_reservations (organization_id, batch_id);
