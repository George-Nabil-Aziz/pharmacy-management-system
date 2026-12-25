-- Acknowledged allergy alerts (US-07-07): who accepted to hand out a medicine in spite of an allergy, and why. Written with the
-- sale. sale_id and sale_line_id belong to the Sales module, whose tables come later, so there is no foreign key to them.
CREATE TABLE patients.allergy_alert_acknowledgements (
    id                   uuid        PRIMARY KEY,
    organization_id      uuid        NOT NULL,
    branch_id            uuid        NOT NULL,
    patient_id           uuid        NOT NULL,
    patient_allergy_id   uuid        NOT NULL,
    active_ingredient_id uuid        NOT NULL,
    medicine_id          uuid        NOT NULL,
    sale_id              uuid        NOT NULL,
    sale_line_id         uuid        NOT NULL,
    prescription_item_id uuid,
    reason_code          varchar(30) NOT NULL CHECK (reason_code IN ('PrescriberConfirmed', 'PatientConfirmedTolerance', 'AllergyRecordIncorrect', 'PurchaseForAnotherPerson', 'Other')),
    reason_text          varchar(500),
    acknowledged_by      uuid        NOT NULL,
    acknowledged_at      timestamptz NOT NULL,
    CONSTRAINT uq_allergy_alert_acknowledgements_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_allergy_alert_acknowledgements_line UNIQUE (sale_line_id, patient_allergy_id),
    CONSTRAINT ck_allergy_alert_acknowledgements_text CHECK (reason_code <> 'Other' OR reason_text IS NOT NULL),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id),
    FOREIGN KEY (organization_id, patient_allergy_id) REFERENCES patients.patient_allergies (organization_id, id),
    FOREIGN KEY (organization_id, active_ingredient_id) REFERENCES catalog.active_ingredients (organization_id, id),
    FOREIGN KEY (organization_id, medicine_id) REFERENCES catalog.medicines (organization_id, id),
    FOREIGN KEY (organization_id, acknowledged_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_allergy_alert_acknowledgements_patient ON patients.allergy_alert_acknowledgements (organization_id, patient_id);
CREATE INDEX ix_allergy_alert_acknowledgements_sale ON patients.allergy_alert_acknowledgements (organization_id, sale_id);

CREATE TRIGGER allergy_alert_acknowledgements_no_update_delete BEFORE UPDATE OR DELETE ON patients.allergy_alert_acknowledgements
    FOR EACH ROW EXECUTE FUNCTION patients.append_only();
CREATE TRIGGER allergy_alert_acknowledgements_no_truncate BEFORE TRUNCATE ON patients.allergy_alert_acknowledgements
    FOR EACH STATEMENT EXECUTE FUNCTION patients.append_only();
