-- Order of the ledger over all batches. Movements of one batch are written under its row lock, so for each batch this is
-- also the order of batch_sequence; occurred_at is not (a posting may have waited for another one).
ALTER TABLE inventory.stock_movements ADD COLUMN position bigint GENERATED ALWAYS AS IDENTITY;
CREATE UNIQUE INDEX ux_stock_movements_position ON inventory.stock_movements (organization_id, branch_id, position);          -- ledger
DROP INDEX inventory.ix_stock_movements_medicine;
CREATE INDEX ix_stock_movements_medicine ON inventory.stock_movements (organization_id, branch_id, medicine_id, position);   -- stock card
