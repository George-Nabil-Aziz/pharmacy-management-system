-- Patient profiles and consents (US-07-01, US-07-02, US-07-03): organization-level, shared by all branches.
CREATE SCHEMA patients;

-- Last number used for patient codes (PAT-NNNNNN).
CREATE TABLE patients.patient_counters (
    organization_id uuid    PRIMARY KEY REFERENCES org.organizations (id),
    last_value      integer NOT NULL
);

-- The phone number is not unique: families share one (BR-07-002). There is no national id column: collecting it, with
-- encryption, is a later story (US-07-13).
CREATE TABLE patients.patients (
    id                  uuid         PRIMARY KEY,
    organization_id     uuid         NOT NULL REFERENCES org.organizations (id),
    patient_code        varchar(20)  NOT NULL,
    full_name           varchar(150) NOT NULL,
    name_normalized     text         NOT NULL,
    mobile_phone_e164   varchar(16)  NOT NULL,
    email               varchar(254),
    address_line        varchar(250),
    date_of_birth       date,
    birth_year          smallint,
    gender              varchar(10)  CHECK (gender IN ('Male', 'Female')),
    allergy_status      varchar(20)  NOT NULL DEFAULT 'Unknown' CHECK (allergy_status IN ('Unknown', 'NoKnownAllergies', 'HasAllergies')),
    status              varchar(20)  NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Inactive', 'Merged', 'Anonymized')),
    deactivated_at      timestamptz,
    deactivation_reason varchar(500),
    created_at          timestamptz  NOT NULL,
    created_by          uuid         NOT NULL,
    updated_at          timestamptz  NOT NULL,
    updated_by          uuid         NOT NULL,
    CONSTRAINT uq_patients_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_patients_code UNIQUE (organization_id, patient_code),
    CONSTRAINT ck_patients_birth CHECK (date_of_birth IS NULL OR birth_year IS NULL),
    FOREIGN KEY (organization_id, created_by) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_patients_phone ON patients.patients (organization_id, mobile_phone_e164);
CREATE INDEX ix_patients_phone_end ON patients.patients (reverse(mobile_phone_e164) text_pattern_ops);
-- Finds names by the beginning of any of their words. Unlike a trigram index it does not depend on the database locale for Arabic.
CREATE INDEX ix_patients_name_words ON patients.patients USING gin (array_to_tsvector(string_to_array(name_normalized, ' ')));

-- Consent events; the effective consent of a purpose is its latest event (FR-07-010).
CREATE TABLE patients.patient_consents (
    id               uuid        PRIMARY KEY,
    seq              bigint      GENERATED ALWAYS AS IDENTITY,
    organization_id  uuid        NOT NULL,
    patient_id       uuid        NOT NULL,
    purpose          varchar(30) NOT NULL CHECK (purpose IN ('MedicalDataStorage', 'Notifications')),
    status           varchar(20) NOT NULL CHECK (status IN ('Granted', 'Withdrawn')),
    method           varchar(20) NOT NULL CHECK (method IN ('Verbal', 'Written', 'Electronic')),
    note             varchar(500),
    branch_id        uuid,
    recorded_by      uuid        NOT NULL,
    recorded_by_name varchar(200) NOT NULL,
    recorded_at      timestamptz NOT NULL,
    CONSTRAINT uq_patient_consents_org_id UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, recorded_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_patient_consents_patient ON patients.patient_consents (organization_id, patient_id, purpose, seq DESC);

CREATE FUNCTION patients.append_only() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION '%.% is append-only (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER patient_consents_no_update_delete BEFORE UPDATE OR DELETE ON patients.patient_consents
    FOR EACH ROW EXECUTE FUNCTION patients.append_only();
CREATE TRIGGER patient_consents_no_truncate BEFORE TRUNCATE ON patients.patient_consents
    FOR EACH STATEMENT EXECUTE FUNCTION patients.append_only();
