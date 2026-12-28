-- Files that a background job makes for one user (US-09-19, US-10-05, US-03-16, US-07-16). The row is written in the transaction
-- of the request. The file is private: only the requester downloads it, and it is deleted when it expires.
CREATE TABLE platform.file_exports (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL,
    branch_id       uuid,
    requested_by    uuid         NOT NULL,
    kind            varchar(50)  NOT NULL,
    parameters      jsonb        NOT NULL,
    correlation_id  varchar(100) NOT NULL,
    status          varchar(20)  NOT NULL DEFAULT 'Queued' CHECK (status IN ('Queued', 'Running', 'Completed', 'Failed', 'Expired')),
    attempts        int          NOT NULL DEFAULT 0,
    file_id         uuid,
    file_name       varchar(200),
    content_type    varchar(100),
    row_count       bigint,
    size_bytes      bigint,
    failure_code    varchar(100),
    requested_at    timestamptz  NOT NULL,
    started_at      timestamptz,
    completed_at    timestamptz,
    expires_at      timestamptz,
    CONSTRAINT uq_file_exports_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_file_exports_file CHECK ((status IN ('Running', 'Completed')) = (file_id IS NOT NULL)),
    CONSTRAINT ck_file_exports_completed CHECK (status NOT IN ('Completed', 'Expired')
        OR (file_name IS NOT NULL AND content_type IS NOT NULL AND row_count IS NOT NULL AND size_bytes IS NOT NULL AND expires_at IS NOT NULL)),
    CONSTRAINT ck_file_exports_failed CHECK ((status = 'Failed') = (failure_code IS NOT NULL))
);
CREATE INDEX ix_file_exports_open ON platform.file_exports (requested_at) WHERE status IN ('Queued', 'Running');
CREATE INDEX ix_file_exports_requester ON platform.file_exports (organization_id, requested_by, requested_at DESC);
CREATE INDEX ix_file_exports_expiry ON platform.file_exports (expires_at) WHERE status = 'Completed';
