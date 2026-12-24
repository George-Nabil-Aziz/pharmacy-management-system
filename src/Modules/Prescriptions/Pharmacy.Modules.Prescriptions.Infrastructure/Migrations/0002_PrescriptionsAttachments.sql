-- Images and scans of prescriptions (US-08-05, US-08-06). The file itself is in the private file storage under file_id.
-- There is no malware scanner yet (A-29), so every file stays 'NotScanned'; the other states are for the scanner to come.
CREATE TABLE prescriptions.prescription_attachments (
    id                uuid        PRIMARY KEY,
    organization_id   uuid        NOT NULL,
    branch_id         uuid        NOT NULL,
    prescription_id   uuid        NOT NULL,
    file_id           uuid        NOT NULL UNIQUE,
    content_type      varchar(50) NOT NULL,
    size_bytes        bigint      NOT NULL CHECK (size_bytes > 0),
    sha256            char(64)    NOT NULL,
    scan_status       varchar(12) NOT NULL DEFAULT 'NotScanned' CHECK (scan_status IN ('Pending', 'Clean', 'Infected', 'ScanFailed', 'NotScanned')),
    scan_completed_at timestamptz,
    is_removed        boolean     NOT NULL DEFAULT false,
    uploaded_by       uuid        NOT NULL,
    uploaded_at       timestamptz NOT NULL,
    CONSTRAINT uq_prescription_attachments_org_id UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, prescription_id) REFERENCES prescriptions.prescriptions (organization_id, id),
    FOREIGN KEY (organization_id, uploaded_by) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_prescription_attachments_prescription ON prescriptions.prescription_attachments (organization_id, prescription_id);
