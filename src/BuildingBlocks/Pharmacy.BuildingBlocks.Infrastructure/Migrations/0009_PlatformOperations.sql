-- What the owner sees about the server: failed runs of the jobs, backups, and proofs that a backup can be restored (US-10-24).
ALTER TABLE platform.job_runs
    ADD COLUMN consecutive_failures integer     NOT NULL DEFAULT 0,
    ADD COLUMN failing_since        timestamptz,  -- start of the first of these failures
    ADD COLUMN retry_requested_at   timestamptz;  -- somebody asked for a run before the interval has passed

-- Good runs are not kept: some jobs run every 30 seconds. Rows are deleted after 30 days.
CREATE TABLE platform.job_failures (
    id          uuid         PRIMARY KEY,
    name        varchar(150) NOT NULL,
    started_at  timestamptz  NOT NULL,
    finished_at timestamptz  NOT NULL,
    error       text         NOT NULL
);
CREATE INDEX ix_job_failures_name ON platform.job_failures (name, started_at DESC);

-- Written by scripts/server/backup.ps1 after each run. A failed one is missing when the database could not be reached either.
CREATE TABLE platform.backup_runs (
    id            uuid         PRIMARY KEY DEFAULT gen_random_uuid(),
    started_at    timestamptz  NOT NULL,
    finished_at   timestamptz  NOT NULL DEFAULT now(),
    status        varchar(10)  NOT NULL CHECK (status IN ('Succeeded', 'Failed')),
    label         varchar(100),            -- name of the folder, without the place
    size_bytes    bigint,                  -- of the database file
    every_minutes integer      NOT NULL CHECK (every_minutes > 0),
    problem       text,                    -- why it failed, or what is wrong although the backup is complete
    CHECK ((status = 'Succeeded') = (label IS NOT NULL AND size_bytes IS NOT NULL)),
    CHECK (status = 'Succeeded' OR problem IS NOT NULL)
);
CREATE INDEX ix_backup_runs_started ON platform.backup_runs (started_at DESC);

CREATE TABLE platform.restore_drills (
    id                   uuid         PRIMARY KEY,
    organization_id      uuid         NOT NULL,
    performed_at         timestamptz  NOT NULL,
    performed_by         uuid         NOT NULL,
    backup_used_at       timestamptz  NOT NULL,
    target_environment   varchar(100) NOT NULL,
    measured_rto_minutes integer      NOT NULL CHECK (measured_rto_minutes >= 0),
    result               varchar(10)  NOT NULL CHECK (result IN ('Passed', 'Failed')),
    notes                varchar(1000),
    recorded_at          timestamptz  NOT NULL,
    UNIQUE (organization_id, id),
    CHECK (backup_used_at <= performed_at)
);
CREATE INDEX ix_restore_drills_performed ON platform.restore_drills (organization_id, performed_at DESC, id DESC);
