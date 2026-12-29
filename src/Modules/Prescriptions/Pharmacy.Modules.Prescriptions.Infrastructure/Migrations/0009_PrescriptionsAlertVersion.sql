-- An acknowledgement is about the allergy as it was (US-08-17): when its severity, reaction or status changes, the alert is open again.
-- The key of an alert contains this moment too. For acknowledgements from before it is unknown, so they are asked again.
ALTER TABLE prescriptions.prescription_alert_overrides
    ALTER COLUMN alert_key TYPE varchar(120),
    ADD COLUMN allergy_changed_at timestamptz NOT NULL DEFAULT 'epoch';
ALTER TABLE prescriptions.prescription_alert_overrides ALTER COLUMN allergy_changed_at DROP DEFAULT;
