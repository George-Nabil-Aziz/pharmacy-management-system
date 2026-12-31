-- Finds patients with the same name, to compare their year of birth (US-07-14). The phone has its index already.
CREATE INDEX ix_patients_name ON patients.patients (organization_id, name_normalized);
