-- Hash chain of the audit log (US-10-03, ADR-008): a job seals committed entries in order, so a later change, deletion or insertion shows.
ALTER TABLE platform.audit_logs
    ADD COLUMN chain_sequence bigint,          -- 1, 2, 3, ... without a gap for each organization
    ADD COLUMN previous_hash  char(64),
    ADD COLUMN hash           char(64),        -- SHA-256 of the entry (SPEC-10 §8.5) and the previous hash
    ADD COLUMN sealed_at      timestamptz,
    ADD CONSTRAINT ck_audit_logs_seal CHECK (num_nulls(chain_sequence, previous_hash, hash, sealed_at) IN (0, 4));
CREATE UNIQUE INDEX uq_audit_logs_chain ON platform.audit_logs (organization_id, chain_sequence) WHERE chain_sequence IS NOT NULL;
CREATE INDEX ix_audit_logs_unsealed ON platform.audit_logs (organization_id, occurred_at, id) WHERE sealed_at IS NULL;

-- The only change that the table allows: setting the four seal columns once. to_jsonb covers every other column, also ones added later.
CREATE OR REPLACE FUNCTION platform.audit_logs_append_only() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND OLD.sealed_at IS NULL AND NEW.sealed_at IS NOT NULL
       AND to_jsonb(NEW) - '{chain_sequence,previous_hash,hash,sealed_at}'::text[] = to_jsonb(OLD) - '{chain_sequence,previous_hash,hash,sealed_at}'::text[] THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'platform.audit_logs is append-only (% is not allowed)', TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;

-- An entry is never written with a seal.
CREATE TRIGGER audit_logs_no_sealed_insert BEFORE INSERT ON platform.audit_logs
    FOR EACH ROW WHEN (NEW.sealed_at IS NOT NULL) EXECUTE FUNCTION platform.audit_logs_append_only();

-- The end of each chain. It only moves forward, so deleting the newest entries shows too.
CREATE TABLE platform.audit_chain_heads (
    organization_id uuid        PRIMARY KEY,
    last_sequence   bigint      NOT NULL,
    last_hash       char(64)    NOT NULL,
    last_sealed_at  timestamptz NOT NULL
);
CREATE FUNCTION platform.audit_chain_heads_forward() RETURNS trigger AS $$
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.organization_id = OLD.organization_id AND NEW.last_sequence > OLD.last_sequence THEN
        RETURN NEW;
    END IF;
    RAISE EXCEPTION 'platform.audit_chain_heads only moves forward (% is not allowed)', TG_OP USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;
CREATE TRIGGER audit_chain_heads_forward BEFORE UPDATE OR DELETE ON platform.audit_chain_heads
    FOR EACH ROW EXECUTE FUNCTION platform.audit_chain_heads_forward();
CREATE TRIGGER audit_chain_heads_no_truncate BEFORE TRUNCATE ON platform.audit_chain_heads
    FOR EACH STATEMENT EXECUTE FUNCTION platform.audit_chain_heads_forward();

CREATE TABLE platform.audit_chain_verifications (
    id                     uuid        PRIMARY KEY,
    organization_id        uuid        NOT NULL,
    trigger                varchar(10) NOT NULL CHECK (trigger IN ('Scheduled', 'OnDemand')),
    is_full                boolean     NOT NULL,       -- from the first entry, not from the last good check
    requested_by           uuid,
    result                 varchar(10) NOT NULL DEFAULT 'Running' CHECK (result IN ('Running', 'Passed', 'Failed')),
    from_sequence          bigint,
    to_sequence            bigint,
    to_hash                char(64),                   -- hash of the last entry that was checked: where the next check starts
    entries_checked        bigint      NOT NULL DEFAULT 0,
    first_failing_sequence bigint,
    failure_reason         varchar(30) CHECK (failure_reason IN ('HashMismatch', 'BrokenLink', 'SequenceGap', 'HeadMismatch', 'UnsealedBacklog')),
    started_at             timestamptz NOT NULL,
    completed_at           timestamptz,
    UNIQUE (organization_id, id),
    CHECK ((result = 'Running') = (completed_at IS NULL)),
    CHECK ((result = 'Failed') = (failure_reason IS NOT NULL)),
    CHECK ((trigger = 'OnDemand') = (requested_by IS NOT NULL))
);
CREATE UNIQUE INDEX uq_audit_chain_verifications_running ON platform.audit_chain_verifications (organization_id) WHERE result = 'Running';
CREATE INDEX ix_audit_chain_verifications_started ON platform.audit_chain_verifications (organization_id, started_at DESC, id DESC);
