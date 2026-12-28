-- Who receives a type of notification when it is not the default of the program (US-10-11). A rule of a branch goes before that of the organization.
CREATE TABLE platform.notification_rules (
    id                 uuid        PRIMARY KEY,
    organization_id    uuid        NOT NULL REFERENCES org.organizations (id),
    branch_id          uuid,
    type               varchar(60) NOT NULL,
    enabled            boolean     NOT NULL,
    recipient_roles    text[]      NOT NULL, -- codes of system roles and ids of custom roles
    recipient_user_ids uuid[]      NOT NULL,
    updated_at         timestamptz NOT NULL,
    updated_by         uuid        NOT NULL,
    UNIQUE (organization_id, id),
    CONSTRAINT uq_notification_rules_type UNIQUE NULLS NOT DISTINCT (organization_id, type, branch_id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, updated_by) REFERENCES identity.users (organization_id, id)
);
