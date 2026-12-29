-- Acknowledged allergy alerts of prescription items (US-08-17). An alert is one allergy of the patient with one medicine, so a new
-- allergy or another medicine is a new alert. The first acknowledgement stays; the same one again changes nothing.
CREATE TABLE prescriptions.prescription_alert_overrides (
    id                   uuid         PRIMARY KEY,
    organization_id      uuid         NOT NULL,
    branch_id            uuid         NOT NULL,
    prescription_id      uuid         NOT NULL,
    prescription_item_id uuid         NOT NULL,
    alert_type           varchar(20)  NOT NULL CHECK (alert_type IN ('Allergy')),
    alert_key            varchar(80)  NOT NULL,
    patient_id           uuid         NOT NULL,
    medicine_id          uuid         NOT NULL,
    patient_allergy_id   uuid         NOT NULL,
    reason               varchar(500) NOT NULL,
    overridden_by        uuid         NOT NULL,
    overridden_by_name   varchar(200) NOT NULL,
    overridden_at        timestamptz  NOT NULL,
    CONSTRAINT uq_prescription_alert_overrides_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_prescription_alert_overrides_alert UNIQUE (organization_id, prescription_item_id, alert_type, alert_key),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, prescription_id) REFERENCES prescriptions.prescriptions (organization_id, id),
    FOREIGN KEY (organization_id, prescription_item_id) REFERENCES prescriptions.prescription_items (organization_id, id),
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, patient_allergy_id) REFERENCES patients.patient_allergies (organization_id, id),
    FOREIGN KEY (organization_id, overridden_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_prescription_alert_overrides_prescription ON prescriptions.prescription_alert_overrides (organization_id, prescription_id);
CREATE INDEX ix_prescription_alert_overrides_patient ON prescriptions.prescription_alert_overrides (organization_id, patient_id);

-- Append-only, except that the anonymization of the patient clears the reason (US-07-17).
CREATE FUNCTION prescriptions.only_reason_cleared() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.reason = '' AND to_jsonb(NEW) - 'reason' = to_jsonb(OLD) - 'reason' THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION '%.% is append-only (% is not allowed)', TG_TABLE_SCHEMA, TG_TABLE_NAME, TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;
CREATE TRIGGER prescription_alert_overrides_no_update_delete BEFORE UPDATE OR DELETE ON prescriptions.prescription_alert_overrides
    FOR EACH ROW EXECUTE FUNCTION prescriptions.only_reason_cleared();
CREATE TRIGGER prescription_alert_overrides_no_truncate BEFORE TRUNCATE ON prescriptions.prescription_alert_overrides
    FOR EACH STATEMENT EXECUTE FUNCTION prescriptions.append_only();
