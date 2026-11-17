-- Identity: users, sessions, rotating refresh tokens, login attempts and lockout (SPEC-01, ADR-005).
CREATE SCHEMA IF NOT EXISTS identity;

CREATE TABLE identity.users (
    id                   uuid         PRIMARY KEY,
    organization_id      uuid         NOT NULL,
    email                varchar(254) NOT NULL,           -- normalized: trimmed, lower case
    full_name            varchar(200) NOT NULL,
    password_hash        text,
    status               varchar(20)  NOT NULL CHECK (status IN ('Invited', 'Active', 'Locked', 'Deactivated')),
    locked_until         timestamptz,
    must_change_password boolean      NOT NULL DEFAULT false,
    security_stamp       uuid         NOT NULL,
    created_at           timestamptz  NOT NULL,
    updated_at           timestamptz  NOT NULL,
    CONSTRAINT uq_users_email UNIQUE (email)              -- e-mail is unique on the whole platform (US-02-04-AC5)
);

CREATE TABLE identity.password_history (
    user_id       uuid        NOT NULL REFERENCES identity.users (id),
    password_hash text        NOT NULL,
    created_at    timestamptz NOT NULL
);
CREATE INDEX ix_password_history_user ON identity.password_history (user_id, created_at DESC);

-- One session per login; its refresh tokens form one rotation family (family id = session id).
CREATE TABLE identity.sessions (
    id               uuid         PRIMARY KEY,
    organization_id  uuid         NOT NULL,
    user_id          uuid         NOT NULL REFERENCES identity.users (id),
    created_at       timestamptz  NOT NULL,
    last_activity_at timestamptz  NOT NULL,
    revoked_at       timestamptz,
    revoke_reason    varchar(30),
    ip_address       varchar(45),
    user_agent       varchar(300)
);
CREATE INDEX ix_sessions_user_active ON identity.sessions (user_id, last_activity_at DESC) WHERE revoked_at IS NULL;

CREATE TABLE identity.refresh_tokens (
    id          uuid        PRIMARY KEY,
    session_id  uuid        NOT NULL REFERENCES identity.sessions (id),
    token_hash  char(64)    NOT NULL,                     -- SHA-256 hex; the token itself is never stored
    issued_at   timestamptz NOT NULL,
    rotated_at  timestamptz,
    CONSTRAINT uq_refresh_tokens_hash UNIQUE (token_hash)
);

-- Lockout keyed by the e-mail hash, so unknown e-mails lock exactly like real accounts (US-01-07-AC4).
CREATE TABLE identity.login_locks (
    email_hash   char(64)    PRIMARY KEY,
    failed_count int         NOT NULL DEFAULT 0,
    locked_until timestamptz
);

CREATE TABLE identity.login_attempts (
    id           uuid         PRIMARY KEY,
    user_id      uuid,
    email_hash   char(64)     NOT NULL,
    ip_address   varchar(45),
    user_agent   varchar(300),
    outcome      varchar(20)  NOT NULL CHECK (outcome IN ('Succeeded', 'Failed', 'Locked', 'RateLimited')),
    failure_code varchar(60),
    occurred_at  timestamptz  NOT NULL
);
CREATE INDEX ix_login_attempts_user ON identity.login_attempts (user_id, occurred_at DESC);
