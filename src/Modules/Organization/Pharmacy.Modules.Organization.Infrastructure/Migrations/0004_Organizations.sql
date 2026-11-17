-- Organizations. The first release serves one organization (ADR-011); the table supports more for later (D-01).
CREATE TABLE org.organizations (
    id         uuid         PRIMARY KEY,
    name       varchar(200) NOT NULL,
    legal_name varchar(200),
    status     varchar(20)  NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Suspended')),
    created_at timestamptz  NOT NULL DEFAULT now()
);

-- Branch operating fields used from the first release.
ALTER TABLE org.branches
    ADD COLUMN time_zone varchar(64) NOT NULL DEFAULT 'Africa/Cairo',
    ADD COLUMN status    varchar(20) NOT NULL DEFAULT 'Active' CHECK (status IN ('Active', 'Inactive'));
