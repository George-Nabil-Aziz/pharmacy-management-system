-- Whether an e-mail address belongs to its user (US-10-15): notifications are only sent to confirmed ones. Every link that was used proves it,
-- because it was sent to that address, and an address never changes.
ALTER TABLE identity.users ADD COLUMN email_confirmed_at timestamptz;
UPDATE identity.users u SET email_confirmed_at = (SELECT min(consumed_at) FROM identity.user_tokens t WHERE t.user_id = u.id);
ALTER TABLE identity.user_tokens DROP CONSTRAINT user_tokens_kind_check, ADD CONSTRAINT user_tokens_kind_check CHECK (kind IN ('PasswordReset', 'Invitation', 'EmailConfirmation'));
