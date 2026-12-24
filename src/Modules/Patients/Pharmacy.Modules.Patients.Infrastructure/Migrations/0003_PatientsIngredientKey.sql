-- Ties an allergy to the catalog's active ingredient, so an ingredient that a patient is allergic to cannot be deleted.
ALTER TABLE patients.patient_allergies
    ADD CONSTRAINT fk_patient_allergies_ingredient FOREIGN KEY (organization_id, active_ingredient_id) REFERENCES catalog.active_ingredients (organization_id, id);
CREATE INDEX ix_patient_allergies_ingredient ON patients.patient_allergies (organization_id, active_ingredient_id) WHERE active_ingredient_id IS NOT NULL;
