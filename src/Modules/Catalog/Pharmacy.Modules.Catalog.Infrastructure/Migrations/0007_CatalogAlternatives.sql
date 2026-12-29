-- Alternatives that somebody linked by hand (US-03-13). One row per direction. Information for a pharmacist, never a claim that
-- one medicine can replace the other (BR-03-017).
CREATE TABLE catalog.medicine_alternatives (
    organization_id         uuid         NOT NULL,
    medicine_id             uuid         NOT NULL,
    alternative_medicine_id uuid         NOT NULL,
    note                    varchar(200),
    created_at              timestamptz  NOT NULL,
    created_by              uuid         NOT NULL,
    PRIMARY KEY (organization_id, medicine_id, alternative_medicine_id),
    CONSTRAINT ck_medicine_alternatives_other CHECK (medicine_id <> alternative_medicine_id),
    CONSTRAINT fk_medicine_alternatives_medicine FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id) ON DELETE CASCADE,
    CONSTRAINT fk_medicine_alternatives_alternative FOREIGN KEY (organization_id, alternative_medicine_id) REFERENCES catalog.medicines (organization_id, id) ON DELETE CASCADE
);
CREATE INDEX ix_medicine_alternatives_reverse ON catalog.medicine_alternatives (organization_id, alternative_medicine_id);
