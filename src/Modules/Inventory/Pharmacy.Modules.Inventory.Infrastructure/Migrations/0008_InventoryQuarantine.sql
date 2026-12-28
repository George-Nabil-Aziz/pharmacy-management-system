-- Who blocked a batch and for which recall (US-04-17). A release clears both with the reason; the audit log keeps them.
ALTER TABLE inventory.batches
    ADD COLUMN quarantined_by uuid,
    ADD COLUMN recall_reference varchar(100),
    ADD CONSTRAINT ck_batches_quarantine_details CHECK (quarantined_at IS NOT NULL OR (quarantine_reason IS NULL AND quarantined_by IS NULL AND recall_reference IS NULL));
