-- Anonymizing a patient (US-07-17) clears everything that names or describes the person. Rows, coded values (ingredient, severity,
-- reason code) and links stay.
ALTER TABLE patients.patients
    ADD COLUMN anonymized_at timestamptz,
    ALTER COLUMN mobile_phone_e164 DROP NOT NULL,
    ALTER COLUMN name_normalized DROP NOT NULL,
    ADD CONSTRAINT ck_patients_contact CHECK (status = 'Anonymized' OR (mobile_phone_e164 IS NOT NULL AND name_normalized IS NOT NULL));

-- Append-only as before, except that the free text of a row can be cleared.
DROP TRIGGER patient_consents_no_update_delete ON patients.patient_consents;
CREATE TRIGGER patient_consents_no_update_delete BEFORE UPDATE OR DELETE ON patients.patient_consents
    FOR EACH ROW EXECUTE FUNCTION patients.append_only_until_cleared('note');
DROP TRIGGER allergy_alert_acknowledgements_no_update_delete ON patients.allergy_alert_acknowledgements;
CREATE TRIGGER allergy_alert_acknowledgements_no_update_delete BEFORE UPDATE OR DELETE ON patients.allergy_alert_acknowledgements
    FOR EACH ROW EXECUTE FUNCTION patients.append_only_until_cleared('reason_text');

-- Which note amends a note, for every note of the list.
CREATE INDEX ix_patient_notes_amends ON patients.patient_notes (organization_id, patient_id, amends_note_id) WHERE amends_note_id IS NOT NULL;
