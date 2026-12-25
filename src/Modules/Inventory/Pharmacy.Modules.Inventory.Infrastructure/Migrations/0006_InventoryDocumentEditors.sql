-- BR-G-28: whoever changed the lines of a draft may not approve it either, not only who began or submitted it.
ALTER TABLE inventory.stock_documents
    ADD COLUMN edited_by uuid[] NOT NULL DEFAULT '{}',
    ADD CONSTRAINT ck_stock_documents_editor CHECK (approved_by IS NULL OR approved_by <> ALL (edited_by));
