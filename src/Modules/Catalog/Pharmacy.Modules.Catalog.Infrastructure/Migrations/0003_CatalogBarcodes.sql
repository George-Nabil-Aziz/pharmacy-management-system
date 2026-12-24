-- Barcodes (US-03-06). A code belongs to one medicine of the organization, active or not (BR-03-004).
CREATE TABLE catalog.medicine_barcodes (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL,
    medicine_id     uuid        NOT NULL,
    code            varchar(32) NOT NULL,
    normalized_code varchar(32) NOT NULL,
    format          varchar(8)  NOT NULL CHECK (format IN ('Gtin', 'Internal')),
    source          varchar(9)  NOT NULL DEFAULT 'Manual' CHECK (source IN ('Manual', 'Import', 'Generated')),
    is_primary      boolean     NOT NULL,
    -- clock_timestamp: several barcodes created in one transaction keep their order.
    created_at      timestamptz NOT NULL DEFAULT clock_timestamp(),
    created_by      uuid        NOT NULL,
    CONSTRAINT ux_medicine_barcodes_normalized UNIQUE (organization_id, normalized_code),
    CONSTRAINT fk_medicine_barcodes_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id) ON DELETE CASCADE
);
CREATE INDEX ix_medicine_barcodes_medicine ON catalog.medicine_barcodes (organization_id, medicine_id);
CREATE UNIQUE INDEX ux_medicine_barcodes_primary ON catalog.medicine_barcodes (organization_id, medicine_id) WHERE is_primary;
