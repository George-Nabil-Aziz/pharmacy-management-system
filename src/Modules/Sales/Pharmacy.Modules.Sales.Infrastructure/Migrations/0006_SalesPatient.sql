-- The patient of a sale (US-06-25, US-07-06). The name is a copy like everything else that a receipt shows.
ALTER TABLE sales.sales
    ADD COLUMN patient_id   uuid,
    ADD COLUMN patient_name varchar(150),
    ADD CONSTRAINT ck_sales_patient CHECK ((patient_id IS NULL) = (patient_name IS NULL)),
    ADD CONSTRAINT fk_sales_patient FOREIGN KEY (organization_id, patient_id) REFERENCES patients.patients (organization_id, id);
CREATE INDEX ix_sales_patient ON sales.sales (organization_id, patient_id) WHERE patient_id IS NOT NULL;
