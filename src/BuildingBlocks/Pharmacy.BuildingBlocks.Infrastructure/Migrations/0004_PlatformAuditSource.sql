-- Who acted and from where (FR-10-002). Entries of background jobs have no user.
ALTER TABLE platform.audit_logs
    ADD COLUMN actor_type varchar(20) NOT NULL DEFAULT 'User' CHECK (actor_type IN ('User', 'System')),
    ADD COLUMN ip_address inet,
    ADD COLUMN user_agent varchar(512),
    ALTER COLUMN actor_user_id DROP NOT NULL,
    ADD CONSTRAINT ck_audit_logs_actor CHECK ((actor_type = 'System') = (actor_user_id IS NULL));
