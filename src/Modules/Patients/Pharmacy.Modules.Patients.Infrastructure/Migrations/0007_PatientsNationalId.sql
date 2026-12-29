-- The optional national ID (US-07-13). The number is encrypted by the application with a key outside the database (NFR-07-007);
-- only the last four digits are readable, to show it masked.
ALTER TABLE patients.patients
    ADD COLUMN national_id_encrypted bytea,
    ADD COLUMN national_id_last4     char(4),
    ADD CONSTRAINT ck_patients_national_id CHECK ((national_id_encrypted IS NULL) = (national_id_last4 IS NULL));
