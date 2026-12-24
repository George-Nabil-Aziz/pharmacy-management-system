-- Contact fields of a user, and the single-use tokens sent by e-mail (US-01-06, US-01-11).
ALTER TABLE identity.users
    ADD COLUMN phone_number       varchar(16),                       -- E.164
    ADD COLUMN preferred_language varchar(2) NOT NULL DEFAULT 'ar' CHECK (preferred_language IN ('ar', 'en'));

CREATE TABLE identity.user_tokens (
    id                 uuid        PRIMARY KEY,
    organization_id    uuid        NOT NULL,
    user_id            uuid        NOT NULL,
    kind               varchar(20) NOT NULL CHECK (kind IN ('PasswordReset', 'Invitation')),
    token_hash         char(64)    NOT NULL,                         -- SHA-256 hex; the token itself is never stored
    issued_at          timestamptz NOT NULL,
    expires_at         timestamptz NOT NULL,
    issued_by_user_id  uuid,                                         -- NULL: the user asked for it
    requested_from_ip  varchar(45),
    consumed_at        timestamptz,
    invalidated_at     timestamptz,
    CONSTRAINT uq_user_tokens_org_id UNIQUE (organization_id, id),
    CONSTRAINT uq_user_tokens_hash UNIQUE (token_hash),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id),
    FOREIGN KEY (organization_id, issued_by_user_id) REFERENCES identity.users (organization_id, id)
);
-- At most one usable token per user and kind.
CREATE UNIQUE INDEX uq_user_tokens_open ON identity.user_tokens (user_id, kind) WHERE consumed_at IS NULL AND invalidated_at IS NULL;
