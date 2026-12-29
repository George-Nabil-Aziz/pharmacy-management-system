-- Last number of a generated barcode (US-03-17). The row lock gives simultaneous requests different numbers, and a request
-- that fails takes none.
CREATE TABLE catalog.internal_barcode_counters (
    organization_id uuid   PRIMARY KEY REFERENCES org.organizations (id),
    last_value      bigint NOT NULL CHECK (last_value BETWEEN 0 AND 9999999999)
);
