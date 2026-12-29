-- A whole pack of a substitute counts completely (US-08-16, FR-08-033), so more than the approved quantity can be dispensed. Cut off at
-- that quantity, the rest of the pack would be forgotten when an earlier sale of the item is voided, and could be given again.
ALTER TABLE prescriptions.prescription_item_substitutions
    DROP CONSTRAINT ck_prescription_item_substitutions_dispensed,
    ADD CONSTRAINT ck_prescription_item_substitutions_dispensed CHECK (dispensed_quantity_base_units >= 0);
