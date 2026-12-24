-- Prescribers and prescriptions with their items and status history (US-08-01…04, SPEC-08 §8).
CREATE SCHEMA prescriptions;

-- Doctors, shared by all branches. The license number is typed by staff and never verified (BR-08-004).
CREATE TABLE prescriptions.prescribers (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL REFERENCES org.organizations (id),
    full_name       varchar(150) NOT NULL,
    normalized_name text         NOT NULL,
    specialty       varchar(100),
    clinic_name     varchar(150),
    phone           varchar(30),
    license_number  varchar(50),
    is_active       boolean      NOT NULL DEFAULT true,
    created_at      timestamptz  NOT NULL,
    created_by      uuid         NOT NULL,
    updated_at      timestamptz  NOT NULL,
    updated_by      uuid         NOT NULL,
    CONSTRAINT uq_prescribers_org_id UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_prescribers_name ON prescriptions.prescribers (organization_id, normalized_name);

-- validity_days is the setting at the time of registration; later changes of the setting do not apply (FR-08-001).
CREATE TABLE prescriptions.prescriptions (
    id                          uuid         PRIMARY KEY,
    organization_id             uuid         NOT NULL,
    branch_id                   uuid         NOT NULL,
    number                      varchar(40)  NOT NULL,
    status                      varchar(20)  NOT NULL DEFAULT 'Draft'
        CHECK (status IN ('Draft', 'PendingVerification', 'Verified', 'PartiallyDispensed', 'FullyDispensed', 'Cancelled', 'Expired')),
    patient_id                  uuid,
    prescriber_id               uuid         NOT NULL,
    prescriber_name_snapshot    varchar(150) NOT NULL,
    prescriber_license_snapshot varchar(50),
    prescription_date           date         NOT NULL,
    validity_days               integer      NOT NULL CHECK (validity_days BETWEEN 1 AND 365),
    expires_on                  date         NOT NULL,
    notes                       varchar(1000),
    verified_by                 uuid,
    verified_at                 timestamptz,
    checklist_version           integer,
    checklist_acknowledgements  jsonb,
    cancel_reason               varchar(500),
    cancelled_by                uuid,
    cancelled_at                timestamptz,
    created_at                  timestamptz  NOT NULL,
    created_by                  uuid         NOT NULL,
    updated_at                  timestamptz  NOT NULL,
    updated_by                  uuid,        -- null: the system (expiry job)
    CONSTRAINT uq_prescriptions_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_prescriptions_number UNIQUE (organization_id, branch_id, number),
    CONSTRAINT ck_prescriptions_expires_on CHECK (expires_on = prescription_date + validity_days),
    CONSTRAINT ck_prescriptions_verification CHECK (
        (verified_by IS NULL) = (verified_at IS NULL)
        AND (status NOT IN ('Verified', 'PartiallyDispensed', 'FullyDispensed') OR verified_by IS NOT NULL)),
    CONSTRAINT ck_prescriptions_cancellation CHECK ((status = 'Cancelled') = (cancelled_at IS NOT NULL AND cancelled_by IS NOT NULL AND cancel_reason IS NOT NULL)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, prescriber_id) REFERENCES prescriptions.prescribers (organization_id, id),
    FOREIGN KEY (organization_id, verified_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, cancelled_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_prescriptions_status ON prescriptions.prescriptions (organization_id, branch_id, status, prescription_date DESC);
CREATE INDEX ix_prescriptions_date ON prescriptions.prescriptions (organization_id, branch_id, prescription_date DESC, id DESC);
CREATE INDEX ix_prescriptions_patient ON prescriptions.prescriptions (organization_id, patient_id) WHERE patient_id IS NOT NULL;
CREATE INDEX ix_prescriptions_prescriber ON prescriptions.prescriptions (organization_id, prescriber_id);

-- Dispensing only changes dispensed_quantity_base_units; the remaining quantity follows from it. It stays 0 when a whole
-- pack had to be dispensed for a smaller rest (FR-08-033). Both are null until a free-text item has a catalog medicine.
CREATE TABLE prescriptions.prescription_items (
    id                             uuid         PRIMARY KEY,
    organization_id                uuid         NOT NULL,
    branch_id                      uuid         NOT NULL,
    prescription_id                uuid         NOT NULL,
    line_no                        integer      NOT NULL,
    medicine_id                    uuid,
    free_text_medicine_name        varchar(200),
    resolved_by                    uuid,
    resolved_at                    timestamptz,
    dosage                         varchar(100),
    frequency                      varchar(100),
    duration_days                  integer      CHECK (duration_days BETWEEN 1 AND 365),
    route                          varchar(20)
        CHECK (route IN ('Oral', 'Topical', 'Injection', 'Inhalation', 'Ophthalmic', 'Otic', 'Nasal', 'Rectal', 'Vaginal', 'Other')),
    instructions                   varchar(500),
    prescribed_quantity            integer      NOT NULL CHECK (prescribed_quantity BETWEEN 1 AND 9999),
    prescribed_unit                varchar(10)  NOT NULL CHECK (prescribed_unit IN ('Pack', 'BaseUnit')),
    prescribed_quantity_base_units integer      CHECK (prescribed_quantity_base_units > 0),
    dispensed_quantity_base_units  integer      NOT NULL DEFAULT 0 CHECK (dispensed_quantity_base_units >= 0),
    remaining_quantity_base_units  integer      GENERATED ALWAYS AS (
        CASE WHEN prescribed_quantity_base_units IS NOT NULL THEN greatest(0, prescribed_quantity_base_units - dispensed_quantity_base_units) END) STORED,
    is_removed                     boolean      NOT NULL DEFAULT false,
    CONSTRAINT uq_prescription_items_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_prescription_items_line UNIQUE (organization_id, prescription_id, line_no),
    CONSTRAINT ck_prescription_items_medicine CHECK (medicine_id IS NOT NULL OR free_text_medicine_name IS NOT NULL),
    CONSTRAINT ck_prescription_items_base_units CHECK ((medicine_id IS NULL) = (prescribed_quantity_base_units IS NULL)),
    CONSTRAINT ck_prescription_items_dispensed CHECK (dispensed_quantity_base_units = 0 OR (medicine_id IS NOT NULL AND NOT is_removed)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, prescription_id) REFERENCES prescriptions.prescriptions (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, resolved_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_prescription_items_medicine ON prescriptions.prescription_items (organization_id, medicine_id) WHERE medicine_id IS NOT NULL;

-- Every status change (FR-08-023). changed_by is null for the system. The user name is kept as it was at that time.
CREATE TABLE prescriptions.prescription_status_history (
    id              uuid         PRIMARY KEY,
    seq             bigint       GENERATED ALWAYS AS IDENTITY,
    organization_id uuid         NOT NULL,
    branch_id       uuid         NOT NULL,
    prescription_id uuid         NOT NULL,
    from_status     varchar(20),
    to_status       varchar(20)  NOT NULL,
    changed_by      uuid,
    changed_by_name varchar(200),
    changed_at      timestamptz  NOT NULL,
    reason          varchar(500),
    CONSTRAINT uq_prescription_status_history_org_id UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, prescription_id) REFERENCES prescriptions.prescriptions (organization_id, id),
    FOREIGN KEY (organization_id, changed_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_prescription_status_history ON prescriptions.prescription_status_history (organization_id, prescription_id, seq);

CREATE FUNCTION prescriptions.append_only() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION '%.% is append-only (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER prescription_status_history_no_update_delete BEFORE UPDATE OR DELETE ON prescriptions.prescription_status_history
    FOR EACH ROW EXECUTE FUNCTION prescriptions.append_only();
CREATE TRIGGER prescription_status_history_no_truncate BEFORE TRUNCATE ON prescriptions.prescription_status_history
    FOR EACH STATEMENT EXECUTE FUNCTION prescriptions.append_only();
