-- Settings stored as typed key/value rows (SPEC-10 §8). One row per explicitly set key; absence means "inherit".
CREATE TABLE org.organization_settings (
    organization_id uuid         NOT NULL,
    key             varchar(100) NOT NULL,
    value           jsonb        NOT NULL,
    version         int          NOT NULL DEFAULT 1,
    updated_by      uuid         NOT NULL,
    updated_at      timestamptz  NOT NULL DEFAULT now(),
    PRIMARY KEY (organization_id, key)
);

CREATE TABLE org.branch_settings (
    organization_id uuid         NOT NULL,
    branch_id       uuid         NOT NULL,
    key             varchar(100) NOT NULL,
    value           jsonb        NOT NULL,
    version         int          NOT NULL DEFAULT 1,
    updated_by      uuid         NOT NULL,
    updated_at      timestamptz  NOT NULL DEFAULT now(),
    PRIMARY KEY (organization_id, branch_id, key)
);
