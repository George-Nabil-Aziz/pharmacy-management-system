-- Two-step sign-in with an authenticator application (US-01-18, US-01-19). A user has at most one factor; removing it deletes the row.
CREATE TABLE identity.user_mfa_factors (
    user_id          uuid        PRIMARY KEY,
    organization_id  uuid        NOT NULL,
    encrypted_secret bytea       NOT NULL,                          -- AES-256-GCM with a key that is not in the database (Auth:MfaKey)
    created_at       timestamptz NOT NULL,
    confirmed_at     timestamptz,                                   -- NULL: the first code was not entered yet, so the factor does not count
    last_used_step   bigint,                                        -- no code of this step or an older one is accepted again
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);

CREATE TABLE identity.mfa_recovery_codes (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL,
    user_id         uuid        NOT NULL REFERENCES identity.user_mfa_factors (user_id) ON DELETE CASCADE,
    code_hash       char(64)    NOT NULL,                           -- HMAC-SHA-256 with the same key: 50 random bits are too few for a plain hash
    created_at      timestamptz NOT NULL,
    used_at         timestamptz,
    UNIQUE (user_id, code_hash),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);

-- A right password of a user with a factor. It only allows entering the code.
CREATE TABLE identity.mfa_challenges (
    id              uuid        PRIMARY KEY,
    organization_id uuid        NOT NULL,
    user_id         uuid        NOT NULL,
    token_hash      char(64)    NOT NULL UNIQUE,                    -- SHA-256; the token itself is never stored
    security_stamp  uuid        NOT NULL,                           -- of the user: a changed password ends the challenge
    issued_at       timestamptz NOT NULL,
    expires_at      timestamptz NOT NULL,
    failed_count    int         NOT NULL DEFAULT 0,
    consumed_at     timestamptz,
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_mfa_challenges_expires ON identity.mfa_challenges (expires_at);

ALTER TABLE identity.login_attempts
    DROP CONSTRAINT login_attempts_outcome_check,
    ADD CONSTRAINT login_attempts_outcome_check CHECK (outcome IN ('Succeeded', 'Failed', 'Locked', 'RateLimited', 'MfaRequired', 'MfaFailed'));
