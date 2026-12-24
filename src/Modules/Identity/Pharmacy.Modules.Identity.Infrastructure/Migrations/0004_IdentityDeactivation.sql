-- Who ended a user's access, when and why (US-01-15).
ALTER TABLE identity.users
    ADD COLUMN deactivated_at      timestamptz,
    ADD COLUMN deactivated_by      uuid,
    ADD COLUMN deactivation_reason varchar(500),
    ADD FOREIGN KEY (organization_id, deactivated_by) REFERENCES identity.users (organization_id, id);
