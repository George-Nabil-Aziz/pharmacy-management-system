-- The event behind a notification, for example the id of the posted receipt: it is told at most once (US-10-10, FR-10-027).
ALTER TABLE platform.notifications ADD COLUMN event_key varchar(200);
ALTER TABLE platform.notifications ADD CONSTRAINT uq_notifications_event UNIQUE (organization_id, type, event_key);
