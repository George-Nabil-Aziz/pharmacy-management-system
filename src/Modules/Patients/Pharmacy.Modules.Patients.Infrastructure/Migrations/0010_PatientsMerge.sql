-- Merging two records of one person (US-07-15). The source stays as a row that names the patient who remains; documents of other modules
-- keep their link to it. A chain is never stored: when that patient is merged later, the sources of before name the new one too.
ALTER TABLE patients.patients
    ADD COLUMN merged_into_patient_id uuid,
    ADD COLUMN merged_at              timestamptz,
    ADD COLUMN merged_by              uuid,
    ADD COLUMN merge_reason           varchar(500),
    ADD CONSTRAINT fk_patients_merged_into FOREIGN KEY (organization_id, merged_into_patient_id) REFERENCES patients.patients (organization_id, id),
    ADD CONSTRAINT fk_patients_merged_by FOREIGN KEY (organization_id, merged_by) REFERENCES identity.users (organization_id, id),
    ADD CONSTRAINT ck_patients_merged CHECK (num_nulls(merged_into_patient_id, merged_at, merged_by) = CASE WHEN status = 'Merged' THEN 0 ELSE 3 END),
    ADD CONSTRAINT ck_patients_not_into_itself CHECK (merged_into_patient_id <> id),
    -- Anonymizing a patient clears the merged records too, and they stay merged.
    DROP CONSTRAINT ck_patients_contact,
    ADD CONSTRAINT ck_patients_contact CHECK (status = 'Anonymized' OR anonymized_at IS NOT NULL OR (mobile_phone_e164 IS NOT NULL AND name_normalized IS NOT NULL));
CREATE INDEX ix_patients_merged_into ON patients.patients (organization_id, merged_into_patient_id) WHERE merged_into_patient_id IS NOT NULL;

-- Where a moved record was written first. Null: it was never moved.
ALTER TABLE patients.patient_allergies ADD COLUMN merged_from_patient_id uuid, ADD FOREIGN KEY (organization_id, merged_from_patient_id) REFERENCES patients.patients (organization_id, id);
ALTER TABLE patients.patient_conditions ADD COLUMN merged_from_patient_id uuid, ADD FOREIGN KEY (organization_id, merged_from_patient_id) REFERENCES patients.patients (organization_id, id);
ALTER TABLE patients.patient_notes ADD COLUMN merged_from_patient_id uuid, ADD FOREIGN KEY (organization_id, merged_from_patient_id) REFERENCES patients.patients (organization_id, id);
ALTER TABLE patients.patient_consents ADD COLUMN merged_from_patient_id uuid, ADD FOREIGN KEY (organization_id, merged_from_patient_id) REFERENCES patients.patients (organization_id, id);
ALTER TABLE patients.allergy_alert_acknowledgements ADD COLUMN merged_from_patient_id uuid, ADD FOREIGN KEY (organization_id, merged_from_patient_id) REFERENCES patients.patients (organization_id, id);

-- A consent that follows from a merge was not given by the patient in any of the three ways.
ALTER TABLE patients.patient_consents DROP CONSTRAINT patient_consents_method_check;
ALTER TABLE patients.patient_consents ADD CONSTRAINT patient_consents_method_check CHECK (method IN ('Verbal', 'Written', 'Electronic', 'SystemMerge'));

-- Two changes are possible in append-only rows: clearing one column of free text (US-07-17), and moving the row to the patient into whom
-- its own one was merged. Everything else of the row stays.
CREATE OR REPLACE FUNCTION patients.append_only_until_cleared() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND COALESCE(to_jsonb(NEW) ->> TG_ARGV[0], '') = '' AND to_jsonb(NEW) - TG_ARGV[0] = to_jsonb(OLD) - TG_ARGV[0] THEN
        RETURN NEW;
    END IF;
    IF TG_OP = 'UPDATE' AND NEW.patient_id <> OLD.patient_id AND NEW.merged_from_patient_id = COALESCE(OLD.merged_from_patient_id, OLD.patient_id)
       AND to_jsonb(NEW) - '{patient_id,merged_from_patient_id}'::text[] = to_jsonb(OLD) - '{patient_id,merged_from_patient_id}'::text[]
       AND EXISTS (SELECT 1 FROM patients.patients p WHERE p.organization_id = OLD.organization_id AND p.id = OLD.patient_id AND p.merged_into_patient_id = NEW.patient_id) THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION '%.% is append-only (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;
