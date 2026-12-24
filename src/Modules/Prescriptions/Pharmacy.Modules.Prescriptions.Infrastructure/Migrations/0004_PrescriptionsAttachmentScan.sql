-- Malware scan of attachments (US-08-05-AC2, AC3). Files of the time without a scanner keep 'NotScanned' until their scan.
ALTER TABLE prescriptions.prescription_attachments
    ADD COLUMN scan_requested_at timestamptz, -- start of the 10 minutes after which the scan has failed
    ADD COLUMN scan_attempted_at timestamptz, -- last attempt; the file that waited longest is next
    ADD COLUMN file_deleted_at   timestamptz; -- when an infected file was deleted from the storage
CREATE INDEX ix_prescription_attachments_unscanned ON prescriptions.prescription_attachments (scan_status, scan_attempted_at) WHERE scan_status IN ('Pending', 'NotScanned');
CREATE INDEX ix_prescription_attachments_to_delete ON prescriptions.prescription_attachments (id) WHERE scan_status = 'Infected' AND file_deleted_at IS NULL;
