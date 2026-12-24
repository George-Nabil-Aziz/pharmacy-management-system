-- Dispensing through sales (US-08-12 to US-08-15). Both tables are append-only: a void adds compensating rows. The ids of sale,
-- sale line and allocation belong to the Sales module, whose tables come later, so there are no foreign keys to them.

-- What was dispensed above the rest of an item because the pack cannot be split (FR-08-033). Everything else dispensed can
-- never be more than was prescribed (BR-08-009): the last line of defence behind the locks of the sale.
ALTER TABLE prescriptions.prescription_items
    ADD COLUMN rounding_excess_base_units integer NOT NULL DEFAULT 0 CHECK (rounding_excess_base_units >= 0),
    ADD CONSTRAINT ck_prescription_items_not_exceeded CHECK (dispensed_quantity_base_units - rounding_excess_base_units <= prescribed_quantity_base_units);

-- One row per batch of a sale line. Batch, medicine, sale number and user name are copies. fill_number stays 0 until refills
-- exist (US-08-19).
CREATE TABLE prescriptions.dispensing_records (
    id                            uuid         PRIMARY KEY,
    seq                           bigint       GENERATED ALWAYS AS IDENTITY,
    organization_id               uuid         NOT NULL,
    branch_id                     uuid         NOT NULL,
    prescription_id               uuid         NOT NULL,
    prescription_item_id          uuid         NOT NULL,
    sale_id                       uuid         NOT NULL,
    sale_number                   varchar(40)  NOT NULL,
    sale_line_id                  uuid         NOT NULL,
    sale_line_allocation_id       uuid         NOT NULL,
    batch_id                      uuid         NOT NULL,
    batch_number                  varchar(50)  NOT NULL,
    expiry_date                   date         NOT NULL,
    medicine_id                   uuid         NOT NULL,
    quantity_base_units           integer      NOT NULL,
    rounding_excess_base_units    integer      NOT NULL DEFAULT 0,
    fill_number                   integer      NOT NULL DEFAULT 0,
    pharmacist_user_id            uuid         NOT NULL, -- who completed or voided the sale
    pharmacist_name               varchar(200) NOT NULL,
    dispensed_at                  timestamptz  NOT NULL,
    business_date                 date         NOT NULL,
    reverses_dispensing_record_id uuid,
    CONSTRAINT uq_dispensing_records_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_dispensing_records_reversed_once UNIQUE (reverses_dispensing_record_id),
    CONSTRAINT ck_dispensing_records_sign CHECK (quantity_base_units <> 0 AND (reverses_dispensing_record_id IS NULL) = (quantity_base_units > 0) AND rounding_excess_base_units * quantity_base_units >= 0),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, prescription_id) REFERENCES prescriptions.prescriptions (organization_id, id),
    FOREIGN KEY (organization_id, prescription_item_id) REFERENCES prescriptions.prescription_items (organization_id, id),
    FOREIGN KEY (organization_id, batch_id) REFERENCES inventory.batches (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, pharmacist_user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, reverses_dispensing_record_id) REFERENCES prescriptions.dispensing_records (organization_id, id)
);
CREATE UNIQUE INDEX uq_dispensing_records_allocation ON prescriptions.dispensing_records (sale_line_allocation_id) WHERE reverses_dispensing_record_id IS NULL;
CREATE INDEX ix_dispensing_records_prescription ON prescriptions.dispensing_records (organization_id, prescription_id, seq);
CREATE INDEX ix_dispensing_records_sale ON prescriptions.dispensing_records (organization_id, sale_id);

-- The register of controlled medicines (BR-08-014). Its format waits for the regulatory review (REG-02).
CREATE TABLE prescriptions.controlled_medicine_register_entries (
    id                            uuid         PRIMARY KEY,
    seq                           bigint       GENERATED ALWAYS AS IDENTITY,
    organization_id               uuid         NOT NULL,
    branch_id                     uuid         NOT NULL,
    entry_number                  varchar(40)  NOT NULL,
    entry_type                    varchar(10)  NOT NULL CHECK (entry_type IN ('Dispensing', 'Reversal')),
    occurred_at                   timestamptz  NOT NULL,
    business_date                 date         NOT NULL,
    medicine_id                   uuid         NOT NULL,
    medicine_name_en              varchar(200) NOT NULL,
    medicine_name_ar              varchar(200),
    strength_text                 varchar(300),
    batch_id                      uuid         NOT NULL,
    batch_number                  varchar(50)  NOT NULL,
    quantity_base_units           integer      NOT NULL,
    balance_after_base_units      integer      NOT NULL CHECK (balance_after_base_units >= 0),
    patient_id                    uuid         NOT NULL,
    patient_name                  varchar(150) NOT NULL,
    prescriber_name               varchar(150) NOT NULL,
    prescriber_license            varchar(50),
    prescription_id               uuid         NOT NULL,
    prescription_number           varchar(40)  NOT NULL,
    sale_id                       uuid         NOT NULL,
    sale_number                   varchar(40)  NOT NULL,
    pharmacist_user_id            uuid         NOT NULL,
    pharmacist_name               varchar(200) NOT NULL,
    dispensing_record_id          uuid         NOT NULL,
    reverses_entry_id             uuid,
    CONSTRAINT uq_controlled_register_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_controlled_register_number UNIQUE (organization_id, branch_id, entry_number),
    CONSTRAINT uq_controlled_register_record UNIQUE (dispensing_record_id),
    CONSTRAINT uq_controlled_register_reversed_once UNIQUE (reverses_entry_id),
    CONSTRAINT ck_controlled_register_sign CHECK (quantity_base_units <> 0 AND (entry_type = 'Reversal') = (quantity_base_units < 0) AND (entry_type = 'Reversal') = (reverses_entry_id IS NOT NULL)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, batch_id) REFERENCES inventory.batches (organization_id, id),
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, prescription_id) REFERENCES prescriptions.prescriptions (organization_id, id),
    FOREIGN KEY (organization_id, pharmacist_user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, dispensing_record_id) REFERENCES prescriptions.dispensing_records (organization_id, id),
    FOREIGN KEY (organization_id, reverses_entry_id) REFERENCES prescriptions.controlled_medicine_register_entries (organization_id, id)
);
CREATE INDEX ix_controlled_register ON prescriptions.controlled_medicine_register_entries (organization_id, branch_id, business_date, seq);
CREATE INDEX ix_controlled_register_sale ON prescriptions.controlled_medicine_register_entries (organization_id, sale_id);

CREATE TRIGGER dispensing_records_no_update_delete BEFORE UPDATE OR DELETE ON prescriptions.dispensing_records
    FOR EACH ROW EXECUTE FUNCTION prescriptions.append_only();
CREATE TRIGGER dispensing_records_no_truncate BEFORE TRUNCATE ON prescriptions.dispensing_records
    FOR EACH STATEMENT EXECUTE FUNCTION prescriptions.append_only();
CREATE TRIGGER controlled_register_no_update_delete BEFORE UPDATE OR DELETE ON prescriptions.controlled_medicine_register_entries
    FOR EACH ROW EXECUTE FUNCTION prescriptions.append_only();
CREATE TRIGGER controlled_register_no_truncate BEFORE TRUNCATE ON prescriptions.controlled_medicine_register_entries
    FOR EACH STATEMENT EXECUTE FUNCTION prescriptions.append_only();
