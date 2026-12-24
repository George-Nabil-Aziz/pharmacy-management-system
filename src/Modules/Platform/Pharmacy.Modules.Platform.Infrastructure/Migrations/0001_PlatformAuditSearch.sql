-- Indexes of the audit search (US-10-04, SPEC-10 §8.1). Each ends with the sort order of the cursor: time, then id.
CREATE INDEX ix_audit_logs_org_time_id ON platform.audit_logs (organization_id, occurred_at DESC, id DESC);
DROP INDEX platform.ix_audit_logs_org_time; -- covered by the index above
CREATE INDEX ix_audit_logs_action ON platform.audit_logs (organization_id, action, occurred_at DESC, id DESC);
CREATE INDEX ix_audit_logs_actor ON platform.audit_logs (organization_id, actor_user_id, occurred_at DESC, id DESC);
CREATE INDEX ix_audit_logs_correlation ON platform.audit_logs (organization_id, correlation_id);
