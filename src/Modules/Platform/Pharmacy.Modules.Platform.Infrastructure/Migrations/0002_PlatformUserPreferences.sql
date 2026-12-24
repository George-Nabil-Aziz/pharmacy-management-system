-- Language and theme of each user (US-10-20). No row: the organization's language and the theme of the device.
CREATE TABLE platform.user_preferences (
    organization_id uuid        NOT NULL,
    user_id         uuid        PRIMARY KEY,
    language        varchar(2)  CHECK (language IN ('ar', 'en')),
    theme           varchar(10) NOT NULL CHECK (theme IN ('Light', 'Dark', 'System')),
    updated_at      timestamptz NOT NULL,
    FOREIGN KEY (organization_id, user_id) REFERENCES identity.users (organization_id, id)
);
