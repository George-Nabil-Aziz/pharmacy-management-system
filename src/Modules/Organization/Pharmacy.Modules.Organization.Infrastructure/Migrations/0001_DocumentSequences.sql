-- Gapless document numbering (BR-G-24): one counter row per organization, branch, document type and year.
CREATE SCHEMA IF NOT EXISTS org;

CREATE TABLE org.document_sequences (
    organization_id uuid        NOT NULL,
    branch_id       uuid        NOT NULL,
    doc_type        varchar(10) NOT NULL,
    year            int         NOT NULL,
    last_value      int         NOT NULL DEFAULT 0 CHECK (last_value >= 0),
    PRIMARY KEY (organization_id, branch_id, doc_type, year)
);
