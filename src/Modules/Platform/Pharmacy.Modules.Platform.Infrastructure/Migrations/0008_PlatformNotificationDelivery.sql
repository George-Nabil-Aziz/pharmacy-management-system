-- Notifications by e-mail and as one daily digest (US-10-15).
ALTER TABLE platform.notification_rules
    ADD COLUMN delivery_mode varchar(12) NOT NULL DEFAULT 'Immediate' CHECK (delivery_mode IN ('Immediate', 'DailyDigest')),
    ADD COLUMN by_email      boolean     NOT NULL DEFAULT false;

ALTER TABLE platform.notification_recipients
    ADD COLUMN waits_for_digest boolean NOT NULL DEFAULT false, -- not in the list yet
    ADD COLUMN digest_id        uuid,                           -- shown in this digest and not on its own
    ADD COLUMN wants_email      boolean NOT NULL DEFAULT false, -- still to be sent
    ADD CONSTRAINT ck_notification_recipients_digest CHECK (NOT waits_for_digest OR digest_id IS NULL);
CREATE INDEX ix_notification_recipients_open ON platform.notification_recipients (organization_id, user_id) WHERE waits_for_digest OR wants_email;
CREATE INDEX ix_notification_recipients_digest ON platform.notification_recipients (digest_id) WHERE digest_id IS NOT NULL;

-- Types that a user does not want by e-mail. They stay in the program.
CREATE TABLE platform.notification_email_opt_outs (
    organization_id uuid        NOT NULL,
    user_id         uuid        NOT NULL,
    type            varchar(60) NOT NULL,
    created_at      timestamptz NOT NULL,
    PRIMARY KEY (user_id, type),
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);
