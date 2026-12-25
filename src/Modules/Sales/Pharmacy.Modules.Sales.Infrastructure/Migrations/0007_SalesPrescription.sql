-- The prescription item that a sale line was dispensed for (US-06-26). Number and rest are copies for the receipt (US-06-27).
ALTER TABLE sales.sale_lines
    ADD COLUMN prescription_item_id              uuid,
    ADD COLUMN prescription_number               varchar(40),
    ADD COLUMN prescription_remaining_base_units integer CHECK (prescription_remaining_base_units >= 0),
    ADD CONSTRAINT ck_sale_lines_prescription CHECK (num_nulls(prescription_item_id, prescription_number, prescription_remaining_base_units) IN (0, 3)),
    ADD CONSTRAINT fk_sale_lines_prescription_item FOREIGN KEY (organization_id, prescription_item_id) REFERENCES prescriptions.prescription_items (organization_id, id);
