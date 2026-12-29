-- A batch that somebody picked at the POS (US-06-15). The reason stands on the line, also when the batch was the first to expire
-- anyway; is_fefo_override says whether FEFO would have taken another one.
ALTER TABLE sales.sale_lines ADD COLUMN batch_reason varchar(250);
ALTER TABLE sales.sale_line_allocations ADD COLUMN is_fefo_override boolean NOT NULL DEFAULT false;
