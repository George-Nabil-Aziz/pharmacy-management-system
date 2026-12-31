-- E-mails that are not worth a day of attempts, such as notifications (US-10-15): the minutes to wait after each failed attempt but the last.
-- Null: the 20 attempts of links and security notices.
ALTER TABLE platform.emails ADD COLUMN retry_minutes int[];
