-- Append-only audit log (BR-G-16, BR-G-25). Rows are written in the same transaction as the business change.
CREATE SCHEMA IF NOT EXISTS platform;

CREATE TABLE platform.audit_logs (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL,
    branch_id       uuid,
    actor_user_id   uuid         NOT NULL,
    action          varchar(100) NOT NULL,
    entity_type     varchar(100) NOT NULL,
    entity_id       uuid         NOT NULL,
    before_json     jsonb,
    after_json      jsonb,
    correlation_id  varchar(100) NOT NULL,
    occurred_at     timestamptz  NOT NULL DEFAULT now()
);

CREATE INDEX ix_audit_logs_org_time ON platform.audit_logs (organization_id, occurred_at DESC);
CREATE INDEX ix_audit_logs_entity   ON platform.audit_logs (organization_id, entity_type, entity_id);

-- The audit log can only grow. Triggers protect it even from the table owner; hash-chain sealing is deferred (D-11).
CREATE FUNCTION platform.audit_logs_append_only() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'platform.audit_logs is append-only (% is not allowed)', TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER audit_logs_no_update_delete BEFORE UPDATE OR DELETE ON platform.audit_logs
    FOR EACH ROW EXECUTE FUNCTION platform.audit_logs_append_only();
CREATE TRIGGER audit_logs_no_truncate BEFORE TRUNCATE ON platform.audit_logs
    FOR EACH STATEMENT EXECUTE FUNCTION platform.audit_logs_append_only();
