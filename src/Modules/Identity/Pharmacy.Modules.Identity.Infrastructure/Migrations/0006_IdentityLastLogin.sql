-- Time of the last successful sign-in (US-01-02-AC1), filled from the login history.
ALTER TABLE identity.users ADD COLUMN last_login_at timestamptz;
UPDATE identity.users u SET last_login_at = (SELECT max(occurred_at) FROM identity.login_attempts a WHERE a.user_id = u.id AND a.outcome = 'Succeeded');

-- For the daily clean-up of old attempts and refresh tokens (NFR-01-013).
CREATE INDEX ix_login_attempts_time ON identity.login_attempts (occurred_at);
CREATE INDEX ix_sessions_created ON identity.sessions (created_at);
