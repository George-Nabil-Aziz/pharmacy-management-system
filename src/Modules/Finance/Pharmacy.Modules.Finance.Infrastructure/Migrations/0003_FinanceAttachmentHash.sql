-- The backup copies a receipt and checks the copy by its SHA-256, as with pictures of prescriptions (scripts/server/backup.ps1).
-- A row from before has no hash, and the database cannot read the file: it gets zeros, which no file has. The backup then reports
-- the file as damaged instead of leaving it out silently. No server has such rows, only databases of developers.
ALTER TABLE finance.expense_attachments ADD COLUMN sha256 char(64) NOT NULL DEFAULT repeat('0', 64);
ALTER TABLE finance.expense_attachments ALTER COLUMN sha256 DROP DEFAULT;
