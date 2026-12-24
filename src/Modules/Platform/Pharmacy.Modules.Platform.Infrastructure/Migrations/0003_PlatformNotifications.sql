-- Notifications and the users who received them (US-10-08). Text is never stored, only the parameters of the translated text.
CREATE TABLE platform.notifications (
    id              uuid         PRIMARY KEY,
    organization_id uuid         NOT NULL,
    branch_id       uuid,
    type            varchar(60)  NOT NULL,
    parameters      jsonb        NOT NULL,
    entity_type     varchar(100),
    entity_id       uuid,
    created_at      timestamptz  NOT NULL,
    UNIQUE (organization_id, id),
    FOREIGN KEY (organization_id, branch_id) REFERENCES org.branches (organization_id, id)
);
CREATE INDEX ix_notifications_created ON platform.notifications (created_at);

CREATE TABLE platform.notification_recipients (
    organization_id uuid        NOT NULL,
    notification_id uuid        NOT NULL,
    user_id         uuid        NOT NULL,
    status          varchar(10) NOT NULL DEFAULT 'Unread' CHECK (status IN ('Unread', 'Read', 'Dismissed')),
    created_at      timestamptz NOT NULL, -- copy of the notification's time, for the index of the list
    read_at         timestamptz,
    dismissed_at    timestamptz,
    PRIMARY KEY (notification_id, user_id),
    FOREIGN KEY (organization_id, notification_id) REFERENCES platform.notifications (organization_id, id) ON DELETE CASCADE,
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);
CREATE INDEX ix_notification_recipients_list ON platform.notification_recipients (user_id, created_at DESC, notification_id DESC);
CREATE INDEX ix_notification_recipients_unread ON platform.notification_recipients (user_id) WHERE status = 'Unread';

-- Last notification of each de-duplication key; one atomic statement decides whether a new one is due.
CREATE TABLE platform.notification_dedup (
    organization_id uuid         NOT NULL,
    dedup_key       varchar(200) NOT NULL,
    last_created_at timestamptz  NOT NULL,
    PRIMARY KEY (organization_id, dedup_key)
);
