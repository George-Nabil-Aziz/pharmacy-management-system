-- Branches. organization_id is kept on every tenant-owned table (ADR-011); one branch in the first release.
CREATE TABLE org.branches (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL,
    code            varchar(10)  NOT NULL,
    name            varchar(200) NOT NULL,
    created_at      timestamptz  NOT NULL DEFAULT now(),
    CONSTRAINT uq_branches_org_code UNIQUE (organization_id, code)
);
