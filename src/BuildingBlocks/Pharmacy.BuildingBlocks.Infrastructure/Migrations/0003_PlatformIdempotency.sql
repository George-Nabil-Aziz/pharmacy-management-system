-- Results of operations that must run once per Idempotency-Key (API-DESIGN §9). The row is written in the transaction of
-- the operation, so a row exists exactly when the operation is committed. A committed row always has a response.
CREATE TABLE platform.idempotency_records (
    organization_id uuid         NOT NULL,
    user_id         uuid         NOT NULL,
    key             uuid         NOT NULL,
    endpoint        varchar(300) NOT NULL,
    request_hash    bytea        NOT NULL,
    response        jsonb,
    created_at      timestamptz  NOT NULL DEFAULT now(),
    PRIMARY KEY (organization_id, user_id, key)
);
CREATE INDEX ix_idempotency_records_created ON platform.idempotency_records (created_at);
