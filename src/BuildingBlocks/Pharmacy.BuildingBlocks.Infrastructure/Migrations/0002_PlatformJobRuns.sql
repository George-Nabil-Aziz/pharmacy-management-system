-- Last run of every background job (ADR-007 amended: hosted services instead of Hangfire).
CREATE TABLE platform.job_runs (
    name             varchar(150) PRIMARY KEY,
    last_started_at  timestamptz  NOT NULL,
    last_finished_at timestamptz  NOT NULL,
    last_status      varchar(20)  NOT NULL CHECK (last_status IN ('Succeeded', 'Failed')),
    last_error       text
);
