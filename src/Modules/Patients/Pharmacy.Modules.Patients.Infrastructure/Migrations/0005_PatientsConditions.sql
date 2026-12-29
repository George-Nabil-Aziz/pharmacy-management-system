-- Chronic conditions that the patient reports (US-07-08). Only users enter them; nothing is derived from sales. An empty name:
-- the patient was anonymized.
CREATE TABLE patients.patient_conditions (
    id               uuid         PRIMARY KEY,
    organization_id  uuid         NOT NULL,
    patient_id       uuid         NOT NULL,
    name             varchar(200) NOT NULL,
    code             varchar(20),
    code_system      varchar(30),
    onset_year       smallint,
    status           varchar(20)  NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Resolved', 'EnteredInError')),
    status_reason    varchar(500),
    recorded_by      uuid         NOT NULL,
    recorded_by_name varchar(200) NOT NULL,
    recorded_at      timestamptz  NOT NULL,
    updated_by       uuid         NOT NULL,
    updated_at       timestamptz  NOT NULL,
    CONSTRAINT uq_patient_conditions_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_patient_conditions_code CHECK (code IS NOT NULL OR code_system IS NULL),
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, recorded_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_patient_conditions_patient ON patients.patient_conditions (organization_id, patient_id);
