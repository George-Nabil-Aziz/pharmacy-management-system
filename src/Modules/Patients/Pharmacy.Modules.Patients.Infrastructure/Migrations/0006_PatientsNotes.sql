-- Restricted notes of pharmacists (US-07-09). A note never changes: a correction is another note that names it.

-- Lets nothing happen to a row but clearing one column of free text, which anonymizing the patient does (US-07-17).
CREATE FUNCTION patients.append_only_until_cleared() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND COALESCE(to_jsonb(NEW) ->> TG_ARGV[0], '') = '' AND to_jsonb(NEW) - TG_ARGV[0] = to_jsonb(OLD) - TG_ARGV[0] THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION '%.% is append-only (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

-- An empty text: the patient was anonymized.
CREATE TABLE patients.patient_notes (
    id              uuid          PRIMARY KEY,
    seq             bigint        GENERATED ALWAYS AS IDENTITY,
    organization_id uuid          NOT NULL,
    patient_id      uuid          NOT NULL,
    text            varchar(2000) NOT NULL,
    amends_note_id  uuid,
    branch_id       uuid,
    author_id       uuid          NOT NULL,
    author_name     varchar(200)  NOT NULL,
    created_at      timestamptz   NOT NULL,
    CONSTRAINT uq_patient_notes_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_patient_notes_patient_id UNIQUE (organization_id, patient_id, id),
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, patient_id, amends_note_id) REFERENCES patients.patient_notes (organization_id, patient_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, author_id) REFERENCES identity.users (organization_id, id)
);

CREATE TRIGGER patient_notes_no_update_delete BEFORE UPDATE OR DELETE ON patients.patient_notes
    FOR EACH ROW EXECUTE FUNCTION patients.append_only_until_cleared('text');
CREATE TRIGGER patient_notes_no_truncate BEFORE TRUNCATE ON patients.patient_notes
    FOR EACH STATEMENT EXECUTE FUNCTION patients.append_only();
