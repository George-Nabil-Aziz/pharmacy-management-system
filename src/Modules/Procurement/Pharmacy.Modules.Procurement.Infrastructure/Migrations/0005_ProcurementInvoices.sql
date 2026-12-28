-- Why a line of a supplier invoice is flagged: its price per pack, its discount, or both. It depends on the tolerance of the
-- moment, so it is stored with the result.
ALTER TABLE procurement.supplier_invoice_lines ADD COLUMN difference varchar(8) CHECK (difference IN ('Price', 'Discount', 'Both'));
UPDATE procurement.supplier_invoice_lines SET difference = 'Price' WHERE is_flagged;
ALTER TABLE procurement.supplier_invoice_lines ADD CONSTRAINT ck_supplier_invoice_lines_difference CHECK (is_flagged = (difference IS NOT NULL));
COMMENT ON COLUMN procurement.supplier_invoice_lines.price_variance_percent IS 'The largest of the comparisons with the receipt, before and after the discount, and with the purchase order; null when it cannot be calculated';
