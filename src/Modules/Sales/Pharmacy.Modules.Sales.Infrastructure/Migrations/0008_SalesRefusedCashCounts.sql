-- Every count of a drawer that was refused because it differed too much and had no explanation (FR-06-024).
CREATE TABLE sales.refused_cash_counts (
    id              uuid          PRIMARY KEY,
    organization_id uuid          NOT NULL,
    branch_id       uuid          NOT NULL,
    cash_session_id uuid          NOT NULL,
    counted_cash    numeric(19,2) NOT NULL CHECK (counted_cash >= 0),
    counted_at      timestamptz   NOT NULL,
    counted_by      uuid          NOT NULL,
    idempotency_key uuid          NOT NULL,
    request_hash    bytea         NOT NULL,
    CONSTRAINT uq_refused_cash_counts_org_id UNIQUE (organization_id, id),
    -- A repeated request is one attempt. The key alone is not enough: a refusal does not use it up, so another amount can come with it.
    CONSTRAINT uq_refused_cash_counts_request UNIQUE (organization_id, cash_session_id, counted_by, idempotency_key, request_hash),
    FOREIGN KEY (organization_id, branch_id, cash_session_id) REFERENCES sales.cash_sessions (organization_id, branch_id, id),
    FOREIGN KEY (organization_id, counted_by) REFERENCES identity.users (organization_id, id)
);

CREATE TRIGGER refused_cash_counts_no_update_delete BEFORE UPDATE OR DELETE ON sales.refused_cash_counts
    FOR EACH ROW EXECUTE FUNCTION sales.append_only();
CREATE TRIGGER refused_cash_counts_no_truncate BEFORE TRUNCATE ON sales.refused_cash_counts
    FOR EACH STATEMENT EXECUTE FUNCTION sales.append_only();
