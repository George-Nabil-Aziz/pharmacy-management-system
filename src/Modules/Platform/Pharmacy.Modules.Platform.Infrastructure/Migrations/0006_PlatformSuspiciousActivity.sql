-- Unusual activity of a business date (US-10-07): one run for each date that was evaluated, and what it found.
CREATE TABLE platform.suspicious_activity_runs (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL REFERENCES org.organizations (id),
    business_date   date        NOT NULL,
    evaluated_at    timestamptz NOT NULL,
    UNIQUE (organization_id, id),
    CONSTRAINT uq_suspicious_activity_runs_date UNIQUE (organization_id, business_date)
);

CREATE TABLE platform.suspicious_activity_findings (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL,
    run_id          uuid        NOT NULL,
    rule            varchar(40) NOT NULL CHECK (rule IN ('ExcessiveVoids', 'ExcessiveDiscountRequests', 'ExcessiveDiscountApprovals', 'AfterHoursLogin', 'FailedLoginBurst')),
    branch_id       uuid, -- null for a sign-in of somebody with several branches
    user_id         uuid        NOT NULL,
    event_count     int         NOT NULL CHECK (event_count > 0),
    threshold       int,        -- as it was then
    sources         jsonb       NOT NULL, -- ids and times of the audit entries, or of the sign-ins
    found_at        timestamptz NOT NULL,
    UNIQUE (organization_id, id),
    CONSTRAINT uq_suspicious_activity_findings UNIQUE NULLS NOT DISTINCT (run_id, rule, branch_id, user_id),
    FOREIGN KEY (organization_id, run_id) REFERENCES platform.suspicious_activity_runs (organization_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);
