-- Imports of medicines from a file and their reports (US-03-14, US-03-15). An import runs inside its request, so a row is written once, with its result.
CREATE TABLE catalog.import_jobs (
    id                            uuid         PRIMARY KEY,
    organization_id               uuid         NOT NULL REFERENCES org.organizations (id),
    file_name                     varchar(150) NOT NULL,
    dry_run                       boolean      NOT NULL,
    match_by                      varchar(7)   NOT NULL CHECK (match_by IN ('Barcode', 'Code')),
    mode                          varchar(12)  NOT NULL CHECK (mode IN ('AllOrNothing', 'SkipInvalid')),
    status                        varchar(19)  NOT NULL CHECK (status IN ('Completed', 'CompletedWithErrors', 'Failed')),
    failure_code                  varchar(60),
    total_rows                    integer      NOT NULL,
    create_count                  integer      NOT NULL,
    update_count                  integer      NOT NULL,
    unchanged_count               integer      NOT NULL,
    error_count                   integer      NOT NULL,
    new_reference_data            jsonb        NOT NULL,
    started_at                    timestamptz  NOT NULL,
    finished_at                   timestamptz  NOT NULL,
    expires_at                    timestamptz  NOT NULL,
    created_by                    uuid         NOT NULL,
    CONSTRAINT ux_import_jobs_id UNIQUE (organization_id, id)
);
CREATE INDEX ix_import_jobs_expires ON catalog.import_jobs (expires_at);

-- What happened, or would happen, to each row of the file.
CREATE TABLE catalog.import_rows (
    organization_id uuid        NOT NULL,
    job_id          uuid        NOT NULL,
    row_number      integer     NOT NULL,
    outcome         varchar(9)  NOT NULL CHECK (outcome IN ('Create', 'Update', 'Unchanged', 'Error')),
    -- No foreign key: the medicine may be deleted later. Null for a new one that is not saved.
    medicine_id     uuid,
    code            text,
    name            text,
    errors          jsonb       NOT NULL,
    changes         jsonb       NOT NULL,
    PRIMARY KEY (organization_id, job_id, row_number),
    CONSTRAINT fk_import_rows_job FOREIGN KEY (organization_id, job_id) REFERENCES catalog.import_jobs (organization_id, id) ON DELETE CASCADE
);

-- A price changed by an import; its reason is the name of the file.
ALTER TABLE catalog.medicine_price_history DROP CONSTRAINT medicine_price_history_change_type_check;
ALTER TABLE catalog.medicine_price_history ADD CONSTRAINT medicine_price_history_change_type_check CHECK (change_type IN ('Initial', 'Change', 'OverrideSet', 'OverrideRemoved', 'Import'));
