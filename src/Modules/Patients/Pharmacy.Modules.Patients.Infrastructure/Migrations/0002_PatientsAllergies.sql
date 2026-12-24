-- Allergies and the log of who read medical data (US-07-04, US-07-05).

-- active_ingredient_id is an id of the Catalog module, checked through its contract when the allergy is recorded.
CREATE TABLE patients.patient_allergies (
    id                   uuid         PRIMARY KEY,
    organization_id      uuid         NOT NULL,
    patient_id           uuid         NOT NULL,
    active_ingredient_id uuid,
    substance_text       varchar(200),
    reaction             varchar(500),
    severity             varchar(20)  NOT NULL CHECK (severity IN ('Mild', 'Moderate', 'Severe', 'Unknown')),
    source               varchar(30)  NOT NULL CHECK (source IN ('PatientReported', 'PrescriberReported', 'PharmacistObserved', 'Document')),
    status               varchar(20)  NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Inactive', 'EnteredInError')),
    status_reason        varchar(500),
    recorded_by          uuid         NOT NULL,
    recorded_by_name     varchar(200) NOT NULL,
    recorded_at          timestamptz  NOT NULL,
    updated_by           uuid         NOT NULL,
    updated_at           timestamptz  NOT NULL,
    CONSTRAINT uq_patient_allergies_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_patient_allergies_substance CHECK ((active_ingredient_id IS NULL) <> (substance_text IS NULL)),
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, recorded_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_patient_allergies_patient ON patients.patient_allergies (organization_id, patient_id);
CREATE UNIQUE INDEX uq_patient_allergies_active_ingredient ON patients.patient_allergies (organization_id, patient_id, active_ingredient_id) WHERE status = 'Active';

-- One row per answer that contains medical data (FR-07-017). The user name is kept as it was at that time.
CREATE TABLE patients.patient_access_logs (
    id              uuid         PRIMARY KEY,
    seq             bigint       GENERATED ALWAYS AS IDENTITY,
    organization_id uuid         NOT NULL,
    patient_id      uuid         NOT NULL,
    user_id         uuid         NOT NULL,
    user_name       varchar(200) NOT NULL,
    branch_id       uuid,
    access_type     varchar(20)  NOT NULL CHECK (access_type IN ('View', 'AllergyCheck', 'Export', 'Reveal')),
    data_categories text[]       NOT NULL CHECK (cardinality(data_categories) > 0),
    endpoint        varchar(200) NOT NULL,
    trace_id        varchar(100) NOT NULL,
    occurred_at     timestamptz  NOT NULL,
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
CREATE INDEX ix_patient_access_logs_patient ON patients.patient_access_logs (organization_id, patient_id, seq DESC);

CREATE TRIGGER patient_access_logs_no_update_delete BEFORE UPDATE OR DELETE ON patients.patient_access_logs
    FOR EACH ROW EXECUTE FUNCTION patients.append_only();
CREATE TRIGGER patient_access_logs_no_truncate BEFORE TRUNCATE ON patients.patient_access_logs
    FOR EACH STATEMENT EXECUTE FUNCTION patients.append_only();
