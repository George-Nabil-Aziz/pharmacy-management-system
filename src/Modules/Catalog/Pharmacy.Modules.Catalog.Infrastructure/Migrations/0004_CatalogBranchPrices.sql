-- Branch price overrides (US-03-08). The effective price is the override when there is one, otherwise the organization price.
CREATE TABLE catalog.branch_medicine_prices (
    organization_id uuid          NOT NULL,
    branch_id       uuid          NOT NULL,
    medicine_id     uuid          NOT NULL,
    pack_price      numeric(19,4) NOT NULL CHECK (pack_price > 0),
    base_unit_price numeric(19,4) CHECK (base_unit_price > 0),
    updated_at      timestamptz   NOT NULL DEFAULT now(),
    updated_by      uuid          NOT NULL,
    PRIMARY KEY (organization_id, medicine_id, branch_id),
    CONSTRAINT fk_branch_medicine_prices_branch FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    CONSTRAINT fk_branch_medicine_prices_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id) ON DELETE CASCADE
);

-- now() is the start of the transaction. A change that waited for another one must still be the newer row.
ALTER TABLE catalog.medicine_price_history ALTER COLUMN changed_at SET DEFAULT clock_timestamp();
