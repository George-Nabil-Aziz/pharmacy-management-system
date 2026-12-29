-- Substitution of a prescribed medicine (US-08-16). A row says that the rest of an item (item_quantity) may be given as
-- substitute_quantity units of another medicine. What it counts on the item follows from what was given of it: rounded down while it
-- is active, so that the item is completely dispensed with its last unit, and rounded up once it ended, so that a rest of a unit is
-- never given a second time as something else.
CREATE TABLE prescriptions.prescription_item_substitutions (
    id                             uuid         PRIMARY KEY,
    organization_id                uuid         NOT NULL,
    branch_id                      uuid         NOT NULL,
    prescription_id                uuid         NOT NULL,
    prescription_item_id           uuid         NOT NULL,
    fill_number                    integer      NOT NULL,
    prescribed_medicine_id         uuid         NOT NULL,
    substitute_medicine_id         uuid         NOT NULL,
    item_quantity_base_units       integer      NOT NULL CHECK (item_quantity_base_units > 0),
    substitute_quantity_base_units integer      NOT NULL CHECK (substitute_quantity_base_units BETWEEN 1 AND 9999),
    dispensed_quantity_base_units  integer      NOT NULL DEFAULT 0, -- without what was given above the quantity because a pack cannot be split
    is_active                      boolean      NOT NULL DEFAULT true,
    counted_quantity_base_units    integer      GENERATED ALWAYS AS (
        ((dispensed_quantity_base_units::bigint * item_quantity_base_units + CASE WHEN is_active THEN 0 ELSE substitute_quantity_base_units - 1 END) / substitute_quantity_base_units)::integer) STORED,
    reason                         varchar(20)  NOT NULL CHECK (reason IN ('GenericSubstitution', 'OutOfStock', 'PatientRequest', 'Other')),
    reason_text                    varchar(500),
    patient_consent_obtained       boolean      NOT NULL,
    is_catalog_alternative         boolean      NOT NULL,
    approved_by                    uuid         NOT NULL,
    approved_by_name               varchar(200) NOT NULL,
    approved_at                    timestamptz  NOT NULL,
    ended_at                       timestamptz,
    CONSTRAINT uq_prescription_item_substitutions_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_prescription_item_substitutions_medicine CHECK (substitute_medicine_id <> prescribed_medicine_id),
    CONSTRAINT ck_prescription_item_substitutions_dispensed CHECK (dispensed_quantity_base_units BETWEEN 0 AND substitute_quantity_base_units),
    CONSTRAINT ck_prescription_item_substitutions_reason CHECK (reason <> 'Other' OR reason_text IS NOT NULL),
    CONSTRAINT ck_prescription_item_substitutions_ended CHECK (is_active = (ended_at IS NULL)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, prescription_id) REFERENCES prescriptions.prescriptions (organization_id, id),
    FOREIGN KEY (organization_id, prescription_item_id) REFERENCES prescriptions.prescription_items (organization_id, id),
    FOREIGN KEY (organization_id, prescribed_medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, substitute_medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, approved_by) REFERENCES identity.users (organization_id, id)
);
CREATE UNIQUE INDEX uq_prescription_item_substitutions_active ON prescriptions.prescription_item_substitutions (organization_id, prescription_item_id) WHERE is_active;
CREATE INDEX ix_prescription_item_substitutions_prescription ON prescriptions.prescription_item_substitutions (organization_id, prescription_id);
CREATE INDEX ix_prescription_item_substitutions_item ON prescriptions.prescription_item_substitutions (organization_id, prescription_item_id);

-- A decision never changes. It ends, its quantity is dispensed, and the anonymization clears its text (US-07-17).
CREATE FUNCTION prescriptions.only_these_columns_change() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND to_jsonb(NEW) - TG_ARGV = to_jsonb(OLD) - TG_ARGV THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION '%.% is immutable (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;
CREATE TRIGGER prescription_item_substitutions_immutable BEFORE UPDATE OR DELETE ON prescriptions.prescription_item_substitutions
    FOR EACH ROW EXECUTE FUNCTION prescriptions.only_these_columns_change('dispensed_quantity_base_units', 'counted_quantity_base_units', 'is_active', 'ended_at', 'reason_text');
CREATE TRIGGER prescription_item_substitutions_no_truncate BEFORE TRUNCATE ON prescriptions.prescription_item_substitutions
    FOR EACH STATEMENT EXECUTE FUNCTION prescriptions.append_only();

-- medicine_id is what was dispensed; the quantities are in its base units. Until now it was always the prescribed medicine.
ALTER TABLE prescriptions.dispensing_records
    ADD COLUMN prescribed_medicine_id uuid,
    ADD COLUMN substitution_id        uuid;
ALTER TABLE prescriptions.dispensing_records DISABLE TRIGGER dispensing_records_no_update_delete;
UPDATE prescriptions.dispensing_records SET prescribed_medicine_id = medicine_id;
ALTER TABLE prescriptions.dispensing_records ENABLE TRIGGER dispensing_records_no_update_delete;
ALTER TABLE prescriptions.dispensing_records
    ALTER COLUMN prescribed_medicine_id SET NOT NULL,
    ADD CONSTRAINT ck_dispensing_records_substitution CHECK ((substitution_id IS NULL) = (medicine_id = prescribed_medicine_id)),
    ADD CONSTRAINT fk_dispensing_records_prescribed_medicine FOREIGN KEY (organization_id, prescribed_medicine_id) REFERENCES catalog.medicines (organization_id, id),
    ADD CONSTRAINT fk_dispensing_records_substitution FOREIGN KEY (organization_id, substitution_id) REFERENCES prescriptions.prescription_item_substitutions (organization_id, id);
CREATE INDEX ix_dispensing_records_item ON prescriptions.dispensing_records (organization_id, prescription_item_id);
