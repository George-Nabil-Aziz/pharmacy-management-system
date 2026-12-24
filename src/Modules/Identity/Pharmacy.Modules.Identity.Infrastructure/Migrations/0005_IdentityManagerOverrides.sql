-- One-time approvals by a manager at a colleague's POS (US-01-17, BR-G-32). Consumed by Sales in its own transaction.
CREATE TABLE identity.manager_overrides (
    id                        uuid         PRIMARY KEY,
    organization_id           uuid         NOT NULL,
    branch_id                 uuid         NOT NULL,
    permission_code           varchar(100) NOT NULL,
    context_type              varchar(40)  NOT NULL,
    context_hash              char(64)     NOT NULL,
    requested_by_user_id      uuid         NOT NULL,
    approved_by_user_id       uuid         NOT NULL,
    reason                    varchar(200),
    issued_at                 timestamptz  NOT NULL,
    expires_at                timestamptz  NOT NULL,
    consumed_at               timestamptz,
    consumed_by_document_type varchar(40),
    consumed_by_document_id   uuid,
    CONSTRAINT uq_manager_overrides_org_id UNIQUE (organization_id, id),
    CONSTRAINT ck_manager_overrides_two_people CHECK (approved_by_user_id <> requested_by_user_id),
    CONSTRAINT ck_manager_overrides_expiry CHECK (expires_at > issued_at),
    CONSTRAINT ck_manager_overrides_consumed CHECK ((consumed_at IS NULL) = (consumed_by_document_type IS NULL) AND (consumed_at IS NULL) = (consumed_by_document_id IS NULL)),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id),
    FOREIGN KEY (organization_id, requested_by_user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, approved_by_user_id) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_manager_overrides_branch_time ON identity.manager_overrides (organization_id, branch_id, issued_at DESC);
